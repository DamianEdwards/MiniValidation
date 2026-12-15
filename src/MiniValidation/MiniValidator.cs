using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace MiniValidation;

/// <summary>
/// Contains methods for performing validation operations with <see cref="Validator"/> on objects whose types, public properties,
/// or public fields are decorated with <see cref="ValidationAttribute"/>s.
/// </summary>
/// <remarks>
/// On a type with validation attributes, direct member validation runs first, followed by type attributes and then the object's
/// validation callback and any registered external validators. A failed stage skips later stages on that object but does not prevent
/// validation of its descendants.
/// </remarks>
public static class MiniValidator
{
    private static readonly TypeDetailsCache _typeDetailsCache = new();
    private static readonly IDictionary<string, string[]> _emptyErrors = new ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>());
    private static readonly ConcurrentDictionary<Type, ExternalValidateDelegate> _externalValidateDelegates = new();
    private static readonly ConcurrentDictionary<Type, ExternalValidateAsyncDelegate> _externalValidateAsyncDelegates = new();

    private delegate IEnumerable<ValidationResult>? ExternalValidateDelegate(object validator, object target, ValidationContext validationContext);
    private delegate Task<IEnumerable<ValidationResult>> ExternalValidateAsyncDelegate(object validator, object target, ValidationContext validationContext);

    /// <summary>
    /// Gets or sets the maximum depth allowed when validating an object with recursion enabled.
    /// Defaults to 32.
    /// </summary>
    public static int MaxDepth { get; set; } = 32;

    /// <summary>
    /// Determines if the specified <see cref="Type"/> has anything to validate.
    /// </summary>
    /// <remarks>
    /// Objects of types with nothing to validate will always return <c>true</c> when passed to <see cref="TryValidate{TTarget}(TTarget, bool, out IDictionary{string, string[]})"/>.
    /// </remarks>
    /// <param name="targetType">The <see cref="Type"/>.</param>
    /// <param name="recurse"><c>true</c> to recursively check descendant types; if <c>false</c> only the target type and its direct members are checked.</param>
    /// <returns><c>true</c> if <paramref name="targetType"/> has anything to validate, <c>false</c> if not.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="targetType"/> is <c>null</c>.</exception>
    public static bool RequiresValidation(Type targetType, bool recurse = true)
    {
        if (targetType is null)
        {
            throw new ArgumentNullException(nameof(targetType));
        }

        if (typeof(IValidatableObject).IsAssignableFrom(targetType)
            || typeof(IAsyncValidatableObject).IsAssignableFrom(targetType)
            || (recurse && typeof(IEnumerable).IsAssignableFrom(targetType)))
        {
            return true;
        }

        var details = _typeDetailsCache.Get(targetType);
        return details.HasValidationAttributes || details.Members.Any(m => m.HasValidationAttributes || recurse);
    }

    /// <summary>
    /// Determines if the specified <see cref="Type"/> has anything to validate, including external validators resolved from a service provider.
    /// </summary>
    /// <remarks>
    /// Objects of types with nothing to validate will always return <c>true</c> when passed to <see cref="TryValidate{TTarget}(TTarget, bool, out IDictionary{string, string[]})"/>.
    /// </remarks>
    /// <param name="targetType">The <see cref="Type"/>.</param>
    /// <param name="serviceProvider">The service provider to use when resolving external validators.</param>
    /// <param name="recurse"><c>true</c> to recursively check descendant types; if <c>false</c> only simple values directly on the target type are checked.</param>
    /// <returns><c>true</c> if <paramref name="targetType"/> has anything to validate, <c>false</c> if not.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="targetType"/> or <paramref name="serviceProvider"/> is <c>null</c>.</exception>
    public static bool RequiresValidation(Type targetType, IServiceProvider serviceProvider, bool recurse = true)
    {
        if (targetType is null)
        {
            throw new ArgumentNullException(nameof(targetType));
        }

        if (serviceProvider is null)
        {
            throw new ArgumentNullException(nameof(serviceProvider));
        }

        return RequiresValidation(targetType, recurse)
            || RequiresExternalValidation(targetType, serviceProvider, recurse, new HashSet<Type>());
    }

    /// <summary>
    /// Determines whether the specific object is valid. This method recursively validates descendant objects.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="errors">A dictionary that contains details of each failed validation.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    /// <example>
    /// <code>
    /// var widget = new Widget { Name = "" };
    /// var isValid = MiniValidator.TryValidate(widget, out var errors);
    /// </code>
    /// </example>
    public static bool TryValidate<TTarget>(TTarget target, out IDictionary<string, string[]> errors)
    {
        return TryValidateImpl(target, null, recurse: true, allowAsync: false, out errors);
    }

    /// <summary>
    /// Determines whether the specific object is valid. This method recursively validates descendant objects.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider to use when creating ValidationContext.</param>
    /// <param name="errors">A dictionary that contains details of each failed validation.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    public static bool TryValidate<TTarget>(TTarget target, IServiceProvider serviceProvider, out IDictionary<string, string[]> errors)
    {
        if (serviceProvider is null)
        {
            throw new ArgumentNullException(nameof(serviceProvider));
        }

        return TryValidateImpl(target, serviceProvider, recurse: true, allowAsync: false, out errors);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <typeparam name="TTarget">The type of the target of validation.</typeparam>
    /// <param name="target">The object to validate.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="errors">A dictionary that contains details of each failed validation.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    public static bool TryValidate<TTarget>(TTarget target, bool recurse, out IDictionary<string, string[]> errors)
    {
        return TryValidateImpl(target, null, recurse, allowAsync: false, out errors);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <typeparam name="TTarget">The type of the target of validation.</typeparam>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider to use when creating ValidationContext.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="errors">A dictionary that contains details of each failed validation.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    public static bool TryValidate<TTarget>(TTarget target, IServiceProvider serviceProvider, bool recurse, out IDictionary<string, string[]> errors)
    {
        if (serviceProvider is null)
        {
            throw new ArgumentNullException(nameof(serviceProvider));
        }

        return TryValidateImpl(target, serviceProvider, recurse, allowAsync: false, out errors);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <typeparam name="TTarget"></typeparam>
    /// <param name="target">The object to validate.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="allowAsync"><c>true</c> to allow asynchronous validation if an object in the graph requires it.</param>
    /// <param name="errors">A dictionary that contains details of each failed validation.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Throw when <paramref name="target"/> requires async validation and <paramref name="allowAsync"/> is <c>false</c>.</exception>
    public static bool TryValidate<TTarget>(TTarget target, bool recurse, bool allowAsync, out IDictionary<string, string[]> errors)
    {
        return TryValidateImpl(target, null, recurse, allowAsync, out errors);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <typeparam name="TTarget"></typeparam>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider to use when creating ValidationContext.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="allowAsync"><c>true</c> to allow asynchronous validation if an object in the graph requires it.</param>
    /// <param name="errors">A dictionary that contains details of each failed validation.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Throw when <paramref name="target"/> requires async validation and <paramref name="allowAsync"/> is <c>false</c>.</exception>
    public static bool TryValidate<TTarget>(TTarget target, IServiceProvider? serviceProvider, bool recurse, bool allowAsync, out IDictionary<string, string[]> errors)
    {
        return TryValidateImpl(target, serviceProvider, recurse, allowAsync, out errors);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <typeparam name="TTarget"></typeparam>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider to use when creating ValidationContext.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="allowAsync"><c>true</c> to allow asynchronous validation if an object in the graph requires it.</param>
    /// <param name="errors">A dictionary that contains details of each failed validation.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Throw when <paramref name="target"/> requires async validation and <paramref name="allowAsync"/> is <c>false</c>.</exception>
    private static bool TryValidateImpl<TTarget>(TTarget target, IServiceProvider? serviceProvider, bool recurse, bool allowAsync, out IDictionary<string, string[]> errors)
    {
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        if (serviceProvider is null && !RequiresValidation(target.GetType(), recurse))
        {
            errors = _emptyErrors;

            // Return true for types with nothing to validate
            return true;
        }

        var typeDetails = _typeDetailsCache.Get(target.GetType());
        if (!allowAsync && (recurse
            ? typeDetails.RequiresAsync
            : typeDetails.HasAsyncValidationAttributes
                || target is IAsyncValidatableObject
                || typeDetails.Members.Any(m => m.HasAsyncValidationAttributes)))
        {
            throw new ArgumentException($"The target type {target.GetType().Name} requires async validation. Call the '{nameof(TryValidateAsync)}' method instead.", nameof(target));
        }

        var validationState = new ValidationState();
        var workingErrors = new Dictionary<string, List<string>>();

        var validateTask = TryValidateImpl(target, serviceProvider, recurse, allowAsync, workingErrors, validationState, CancellationToken.None);

        bool isValid;

        if (validateTask.IsCompleted)
        {
            isValid = validateTask.GetAwaiter().GetResult();
        }
        else
        {
            // This is a backstop check as TryValidateImpl and the methods it calls should all be doing this check as the object
            // graph is walked during validation.
            try
            {
                ThrowIfAsyncNotAllowed(validateTask.IsCompleted, allowAsync);
            }
            catch (Exception)
            {
                // Always observe the ValueTask
                _ = validateTask.AsTask().GetAwaiter().GetResult();
                throw;
            }

            isValid = validateTask.AsTask().GetAwaiter().GetResult();
        }

        errors = MapToFinalErrorsResult(workingErrors);

        return isValid;
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    public static ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> TryValidateAsync<TTarget>(TTarget target, CancellationToken cancellationToken = default)
    {
        return TryValidateImplAsync(target, null, recurse: true, cancellationToken);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider to use when creating ValidationContext.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="target"/> is <c>null</c>.</exception>
    public static ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> TryValidateAsync<TTarget>(TTarget target, IServiceProvider serviceProvider, CancellationToken cancellationToken = default)
    {
        if (serviceProvider is null)
        {
            throw new ArgumentNullException(nameof(serviceProvider));
        }

        return TryValidateImplAsync(target, serviceProvider, recurse: true, cancellationToken);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c> and the validation errors.</returns>
    /// <exception cref="ArgumentNullException"></exception>
    public static ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> TryValidateAsync<TTarget>(TTarget target, bool recurse, CancellationToken cancellationToken = default)
    {
        return TryValidateImplAsync(target, null, recurse, cancellationToken);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider to use when creating ValidationContext.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c> and the validation errors.</returns>
    /// <exception cref="ArgumentNullException"></exception>
    public static ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> TryValidateAsync<TTarget>(TTarget target, IServiceProvider? serviceProvider, bool recurse, CancellationToken cancellationToken = default)
    {
        return TryValidateImplAsync(target, serviceProvider, recurse, cancellationToken);
    }

    /// <summary>
    /// Determines whether the specific object is valid.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider to use when creating ValidationContext.</param>
    /// <param name="recurse"><c>true</c> to recursively validate descendant objects; if <c>false</c> only simple values directly on <paramref name="target"/> are validated.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns><c>true</c> if <paramref name="target"/> is valid; otherwise <c>false</c> and the validation errors.</returns>
    /// <exception cref="ArgumentNullException"></exception>
    private static ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> TryValidateImplAsync<TTarget>(TTarget target, IServiceProvider? serviceProvider, bool recurse, CancellationToken cancellationToken)
    {
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        IDictionary<string, string[]>? errors;

        if (serviceProvider is null && !RequiresValidation(target.GetType(), recurse))
        {
            errors = _emptyErrors;

            // Return true for types with nothing to validate
            return ValueTask.FromResult((true, errors));
        }

        var validationState = new ValidationState();
        var workingErrors = new Dictionary<string, List<string>>();
        var validationTask = TryValidateImpl(target, serviceProvider, recurse, allowAsync: true, workingErrors, validationState, cancellationToken);

        if (validationTask.IsCompleted)
        {
            var isValid = validationTask.GetAwaiter().GetResult();
            errors = MapToFinalErrorsResult(workingErrors);

            return ValueTask.FromResult((isValid, errors));
        }

        // Handle async completion
        return HandleTryValidateAsyncResult(validationTask, workingErrors);
    }

    private static async ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> HandleTryValidateAsyncResult(ValueTask<bool> validationTask, Dictionary<string, List<string>> workingErrors)
    {
        var isValid = await validationTask.ConfigureAwait(false);

        var errors = MapToFinalErrorsResult(workingErrors);

        return (isValid, errors);
    }

    private static async ValueTask<bool> TryValidateImpl(
        object target,
        IServiceProvider? serviceProvider,
        bool recurse,
        bool allowAsync,
        Dictionary<string, List<string>> workingErrors,
        ValidationState validationState,
        CancellationToken cancellationToken,
        List<ValidationResult>? validationResults = null,
        string? prefix = null,
        int currentDepth = 0,
        string? enumerablePrefix = null)
    {
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var targetType = target.GetType();
        if (TypeDetailsCache.IsNonValidatableType(targetType))
        {
            return true;
        }

        // Once we get to this point we have to box the target in order to track whether we've validated it or not
        var validatedObjects = validationState.ValidatedObjects;
        if (validatedObjects.TryGetValue(target, out var result))
        {
            // If there's a null result it means this object is the one currently being validated
            // so just skip this reference to it by returning true. If there is a result it means
            // we already validated this object as part of this validation operation.
            return !result.HasValue || result == true;
        }

        // Add current target to tracking dictionary in null (validating) state
        validatedObjects.Add(target, null);

        var typeDetails = _typeDetailsCache.Get(targetType);

        var isValid = true;
        var membersToRecurse = recurse ? new Dictionary<MemberDetails, object>() : null;
        var validationContext = new ValidationContext(target, serviceProvider: serviceProvider, items: null);

        foreach (var member in typeDetails.Members)
        {
            // Skip members that don't have validation attributes if we're not recursing
            if (!(member.HasValidationAttributes || recurse))
            {
                continue;
            }

            var memberValue = member.GetValue(target);
            var memberValueType = memberValue?.GetType();

            if (member.HasValidationAttributes)
            {
                validationContext.MemberName = member.Name;
                validationContext.DisplayName = GetDisplayName(member);
                validationResults ??= new();
                var memberIsValid = await TryValidateAttributes(memberValue, validationContext, validationResults, member.ValidationAttributes,
                    member.HasAsyncValidationAttributes, allowAsync, cancellationToken).ConfigureAwait(false);

                if (!memberIsValid)
                {
                    ProcessValidationResults(member.Name, validationResults, workingErrors, prefix);
                    isValid = false;
                }
            }

            if (recurse && !member.SkipRecursion && memberValue is not null && memberValueType is not null &&
                !TypeDetailsCache.IsNonValidatableType(memberValueType) &&
                (member.Recurse
                 || typeof(IValidatableObject).IsAssignableFrom(memberValueType)
                 || typeof(IAsyncValidatableObject).IsAssignableFrom(memberValueType)
                 || HasRecursiveValidation(memberValueType)
                 || (serviceProvider is not null && currentDepth <= MaxDepth
                     && RequiresExternalValidation(memberValueType, serviceProvider, recurse: true, new HashSet<Type>(), validationState))))
            {
                membersToRecurse!.Add(member, memberValue);
            }
        }

        // Short-circuit only the local validation stages on types with type attributes, not the recursive traversal.
        var runObjectCallback = true;
        if (typeDetails.HasValidationAttributes)
        {
            if (isValid)
            {
                if (validationContext.MemberName is not null)
                {
                    validationContext = new ValidationContext(target, serviceProvider: serviceProvider, items: null);
                }

                validationResults ??= new();
                isValid = await TryValidateAttributes(target, validationContext, validationResults, typeDetails.ValidationAttributes,
                    typeDetails.HasAsyncValidationAttributes, allowAsync, cancellationToken).ConfigureAwait(false);
                if (!isValid)
                {
                    ProcessValidationResults(validationResults, workingErrors, prefix);
                    validationResults.Clear();
                }
            }

            runObjectCallback = isValid;
        }

        if (recurse && currentDepth <= MaxDepth)
        {
            if (serviceProvider is not null)
            {
                foreach (var member in typeDetails.ExternalCandidates)
                {
                    if (RequiresExternalValidation(member.Type, serviceProvider, recurse: true, new HashSet<Type>(), validationState)
                        && member.GetValue(target) is { } memberValue
                        && !TypeDetailsCache.IsNonValidatableType(memberValue.GetType()))
                    {
                        membersToRecurse!.Add(member, memberValue);
                    }
                }
            }

            // Validate IEnumerable
            if (target is IEnumerable targets)
            {
                RuntimeHelpers.EnsureSufficientExecutionStack();

                var validateTask = TryValidateEnumerable(targets, serviceProvider, recurse, allowAsync, workingErrors, validationState, cancellationToken, validationResults, enumerablePrefix ?? prefix, currentDepth);

                try
                {
                    ThrowIfAsyncNotAllowed(validateTask.IsCompleted, allowAsync);
                }
                catch (Exception)
                {
                    // Always observe the ValueTask
                    _ = await validateTask.ConfigureAwait(false);
                    throw;
                }

                isValid = await validateTask.ConfigureAwait(false) && isValid;
            }

            // Validate complex members
            if (membersToRecurse!.Count > 0)
            {
                foreach (var member in membersToRecurse)
                {
                    var memberDetails = member.Key;
                    var memberValue = member.Value;

                    if (memberValue != null)
                    {
                        RuntimeHelpers.EnsureSufficientExecutionStack();

                        var memberPrefix = $"{prefix}{memberDetails.Name}";
                        ValueTask<bool> validateTask;
                        if (memberDetails.IsEnumerable && memberValue is IEnumerable memberValues)
                        {
                            // Collections with type attributes validate themselves, including registered validators, in TryValidateImpl.
                            validateTask = _typeDetailsCache.Get(memberValue.GetType()).HasValidationAttributes
                                ? TryValidateImpl(memberValue, serviceProvider, recurse, allowAsync, workingErrors, validationState, cancellationToken, validationResults, memberPrefix + ".", currentDepth, enumerablePrefix: memberPrefix)
                                : TryValidateEnumerable(memberValues, serviceProvider, recurse, allowAsync, workingErrors, validationState, cancellationToken, validationResults, memberPrefix, currentDepth, validateCollection: true);
                        }
                        else
                        {
                            validateTask = TryValidateImpl(memberValue, serviceProvider, recurse, allowAsync, workingErrors, validationState, cancellationToken, validationResults, memberPrefix + ".", currentDepth + 1,
                                enumerablePrefix: memberValue is IEnumerable && _typeDetailsCache.Get(memberValue.GetType()).HasValidationAttributes ? memberPrefix : null);
                        }

                        try
                        {
                            ThrowIfAsyncNotAllowed(validateTask.IsCompleted, allowAsync);
                        }
                        catch (Exception)
                        {
                            // Always observe the ValueTask
                            _ = await validateTask.ConfigureAwait(false);
                            throw;
                        }

                        isValid = await validateTask.ConfigureAwait(false) && isValid;
                    }
                }
            }
        }

        // Prefer IAsyncValidatableObject.ValidateAsync over the inherited IValidatableObject.Validate, matching Validator.TryValidateObjectAsync
        if (runObjectCallback && target is IAsyncValidatableObject asyncValidatable)
        {
            ThrowIfAsyncNotAllowed(allowAsync);

            // Reset validation context
            validationContext.MemberName = null;
            validationContext.DisplayName = validationContext.ObjectType.Name;

            var validatableResults = asyncValidatable.ValidateAsync(validationContext, cancellationToken);
            if (validatableResults is not null)
            {
                await foreach (var validatableResult in validatableResults.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    AddValidationResult(validatableResult, workingErrors, prefix);
                    isValid = false;
                }
            }
        }
        else if (runObjectCallback && target is IValidatableObject validatable)
        {
            // Reset validation context
            validationContext.MemberName = null;
            validationContext.DisplayName = validationContext.ObjectType.Name;

            var validatableResults = validatable.Validate(validationContext);
            if (validatableResults is not null)
            {
                isValid = ProcessValidationResults(validatableResults, workingErrors, prefix) && isValid;
            }
        }

        // Registered validators belong to the object-callback stage, so failed type-attribute stages skip them too.
        if (runObjectCallback && serviceProvider is not null)
        {
            isValid = await ValidateWithExternalValidators(target, targetType, serviceProvider, validationContext, validationState, allowAsync, workingErrors, prefix, cancellationToken).ConfigureAwait(false) && isValid;
        }

        // Update state of target in tracking dictionary
        validatedObjects[target] = isValid;

        return isValid;

        static string GetDisplayName(MemberDetails member)
        {
            return member.DisplayAttribute?.GetName() ?? member.Name;
        }
    }

    private static bool HasRecursiveValidation(Type type)
    {
        var details = _typeDetailsCache.Get(type);
        return details.HasValidationAttributes || details.Members.Any(m => m.Recurse);
    }

    private static ValueTask<bool> TryValidateAttributes(
        object? value, ValidationContext context, List<ValidationResult> results, ValidationAttribute[] attributes,
        bool hasAsyncAttributes, bool allowAsync, CancellationToken cancellationToken)
    {
#if NET11_0_OR_GREATER
        if (hasAsyncAttributes)
        {
            ThrowIfAsyncNotAllowed(allowAsync);
            return new(Validator.TryValidateValueAsync(value, context, results, attributes, cancellationToken));
        }
#endif
        return ValueTask.FromResult(Validator.TryValidateValue(value!, context, results, attributes));
    }

    private static void ThrowIfAsyncNotAllowed(bool taskCompleted, bool allowAsync)
    {
        if (!taskCompleted)
        {
            ThrowIfAsyncNotAllowed(allowAsync);
        }
    }

    private static void ThrowIfAsyncNotAllowed(bool allowAsync)
    {
        if (!allowAsync)
        {
            throw new InvalidOperationException($"An object in the validation graph requires async validation. Call the '{nameof(TryValidateAsync)}' method instead.");
        }
    }

    private static async ValueTask<bool> ValidateWithExternalValidators(
        object target, Type targetType, IServiceProvider serviceProvider, ValidationContext validationContext,
        ValidationState validationState, bool allowAsync, Dictionary<string, List<string>> workingErrors, string? prefix, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        validationContext.MemberName = null;
        validationContext.DisplayName = validationContext.ObjectType.Name;

        var externalResults = ValidateExternal(target, targetType, serviceProvider, validationContext, validationState);
        var isValid = externalResults is null || ProcessValidationResults(externalResults, workingErrors, prefix);

        var externalAsyncResults = await ValidateExternalAsync(target, targetType, serviceProvider, validationContext, validationState, allowAsync, cancellationToken).ConfigureAwait(false);
        return (externalAsyncResults is null || ProcessValidationResults(externalAsyncResults, workingErrors, prefix)) && isValid;
    }

    private static IEnumerable<ValidationResult>? ValidateExternal(object target, Type targetType, IServiceProvider serviceProvider, ValidationContext validationContext, ValidationState validationState)
    {
        var validatorServiceType = typeof(IValidate<>).MakeGenericType(targetType);
        var validators = validationState.ResolveValidators(serviceProvider, validatorServiceType);
        if (validators is null)
        {
            return null;
        }

        List<ValidationResult>? results = null;
        var validate = _externalValidateDelegates.GetOrAdd(targetType, CreateExternalValidateDelegate);
        foreach (var validator in validators)
        {
            var validatorResults = validate(validator, target, validationContext);
            if (validatorResults is null)
            {
                continue;
            }

            results ??= new();
            results.AddRange(validatorResults);
        }

        return results;
    }

    private static async ValueTask<IEnumerable<ValidationResult>?> ValidateExternalAsync(
        object target,
        Type targetType,
        IServiceProvider serviceProvider,
        ValidationContext validationContext,
        ValidationState validationState,
        bool allowAsync,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var validatorServiceType = typeof(IAsyncValidate<>).MakeGenericType(targetType);
        var validators = validationState.ResolveValidators(serviceProvider, validatorServiceType);
        if (validators is null)
        {
            return null;
        }

        ThrowIfAsyncNotAllowed(allowAsync);

        List<ValidationResult>? results = null;
        var validate = _externalValidateAsyncDelegates.GetOrAdd(targetType, CreateExternalValidateAsyncDelegate);
        foreach (var validator in validators)
        {
            var validatorResults = await validate(validator, target, validationContext).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (validatorResults is null)
            {
                continue;
            }

            results ??= new();
            results.AddRange(validatorResults);
        }

        return results;
    }

    private static List<object>? GetExternalValidators(IServiceProvider serviceProvider, Type validatorServiceType)
    {
        var enumerableServiceType = typeof(IEnumerable<>).MakeGenericType(validatorServiceType);
        var enumerableService = serviceProvider.GetService(enumerableServiceType);
        if (enumerableService is IEnumerable enumerable)
        {
            List<object>? validators = null;
            foreach (var validator in enumerable)
            {
                if (validator is null)
                {
                    continue;
                }

                if (!validatorServiceType.IsInstanceOfType(validator))
                {
                    throw new InvalidOperationException($"Service provider returned a service that is not assignable to {validatorServiceType}.");
                }

                validators ??= new();
                validators.Add(validator);
            }

            if (validators is not null)
            {
                return validators;
            }
        }
        else if (enumerableService is not null)
        {
            throw new InvalidOperationException($"Service provider returned a service that is not assignable to {enumerableServiceType}.");
        }

        var service = serviceProvider.GetService(validatorServiceType);
        if (service is null)
        {
            return null;
        }

        if (!validatorServiceType.IsInstanceOfType(service))
        {
            throw new InvalidOperationException($"Service provider returned a service that is not assignable to {validatorServiceType}.");
        }

        return new List<object> { service };
    }

    private static bool RequiresExternalValidation(Type targetType, IServiceProvider serviceProvider, bool recurse, HashSet<Type> visited, ValidationState? validationState = null)
    {
        if (TypeDetailsCache.IsNonValidatableType(targetType) || !visited.Add(targetType))
        {
            return false;
        }

        if (HasValidators(typeof(IValidate<>).MakeGenericType(targetType))
            || HasValidators(typeof(IAsyncValidate<>).MakeGenericType(targetType)))
        {
            return true;
        }

        if (!recurse)
        {
            return false;
        }

        var enumerableType = TypeDetailsCache.GetExternalEnumerableType(targetType);
        if (enumerableType is not null
            && ((!enumerableType.IsSealed && !TypeDetailsCache.IsNonValidatableType(enumerableType))
                || RequiresExternalValidation(enumerableType, serviceProvider, recurse, visited, validationState)))
        {
            return true;
        }

        var typeDetails = _typeDetailsCache.Get(targetType);
        return typeDetails.Members.Any(member => !member.SkipRecursion && RequiresExternalValidation(member.Type, serviceProvider, recurse, visited, validationState))
            || typeDetails.ExternalCandidates.Any(member => RequiresExternalValidation(member.Type, serviceProvider, recurse, visited, validationState));

        bool HasValidators(Type serviceType)
        {
            // Prefer a registration-only lookup so discovery doesn't activate validators.
            if (serviceProvider.GetService(typeof(IServiceProviderIsService)) is IServiceProviderIsService isService)
            {
                return isService.IsService(serviceType);
            }

            return validationState is null
                ? GetExternalValidators(serviceProvider, serviceType) is not null
                : validationState.ProbeValidators(serviceProvider, serviceType);
        }
    }

    private sealed class ValidationState
    {
        // A null value records a known registration whose prefetched instances have been consumed.
        private Dictionary<Type, List<object>?>? _validatorRegistrations;

        public Dictionary<object, bool?> ValidatedObjects { get; } = new();

        public bool ProbeValidators(IServiceProvider serviceProvider, Type serviceType)
        {
            if (_validatorRegistrations?.ContainsKey(serviceType) == true)
            {
                return true;
            }

            if (GetExternalValidators(serviceProvider, serviceType) is not { } validators)
            {
                return false;
            }

            (_validatorRegistrations ??= new()).Add(serviceType, validators);
            return true;
        }

        public List<object>? ResolveValidators(IServiceProvider serviceProvider, Type serviceType)
        {
            if (_validatorRegistrations is not null
                && _validatorRegistrations.TryGetValue(serviceType, out var pending)
                && pending is not null)
            {
                _validatorRegistrations[serviceType] = null;
                return pending;
            }

            var validators = GetExternalValidators(serviceProvider, serviceType);
            if (validators is not null)
            {
                (_validatorRegistrations ??= new())[serviceType] = null;
            }

            return validators;
        }
    }

    private static ExternalValidateDelegate CreateExternalValidateDelegate(Type targetType)
    {
        var method = typeof(MiniValidator).GetMethod(nameof(ValidateExternalCore), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(targetType);
        return (ExternalValidateDelegate)Delegate.CreateDelegate(typeof(ExternalValidateDelegate), method);
    }

    private static ExternalValidateAsyncDelegate CreateExternalValidateAsyncDelegate(Type targetType)
    {
        var method = typeof(MiniValidator).GetMethod(nameof(ValidateExternalAsyncCore), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(targetType);
        return (ExternalValidateAsyncDelegate)Delegate.CreateDelegate(typeof(ExternalValidateAsyncDelegate), method);
    }

    private static IEnumerable<ValidationResult>? ValidateExternalCore<TTarget>(object validator, object target, ValidationContext validationContext)
    {
        return ((IValidate<TTarget>)validator).Validate((TTarget)target, validationContext);
    }

    private static Task<IEnumerable<ValidationResult>> ValidateExternalAsyncCore<TTarget>(object validator, object target, ValidationContext validationContext)
    {
        return ((IAsyncValidate<TTarget>)validator).ValidateAsync((TTarget)target, validationContext);
    }

    private static async ValueTask<bool> TryValidateEnumerable(
        IEnumerable items,
        IServiceProvider? serviceProvider,
        bool recurse,
        bool allowAsync,
        Dictionary<string, List<string>> workingErrors,
        ValidationState validationState,
        CancellationToken cancellationToken,
        List<ValidationResult>? validationResults,
        string? prefix = null,
        int currentDepth = 0,
        bool validateCollection = false)
    {
        var validatedObjects = validationState.ValidatedObjects;
        var collectionProvider = serviceProvider is not null && validateCollection && !TypeDetailsCache.IsNonValidatableType(items.GetType())
            ? serviceProvider
            : null;
        if (collectionProvider is not null && !validatedObjects.TryAdd(items, null))
        {
            return validatedObjects[items] != false;
        }

        var isValid = true;
        // Validate each instance in the collection
        var index = 0;
        foreach (var item in items)
        {
            if (item is null)
            {
                continue;
            }

            var itemPrefix = $"{prefix}[{index}].";

            var validateTask = TryValidateImpl(item, serviceProvider, recurse, allowAsync, workingErrors, validationState, cancellationToken, validationResults, itemPrefix, currentDepth + 1);
            try
            {
                ThrowIfAsyncNotAllowed(validateTask.IsCompleted, allowAsync);
            }
            catch (Exception)
            {
                // Always observe the ValueTask
                _ = await validateTask.ConfigureAwait(false);
                throw;
            }

            isValid = await validateTask.ConfigureAwait(false) && isValid;
            index++;
        }

        if (collectionProvider is not null)
        {
            var validationContext = new ValidationContext(items, serviceProvider: collectionProvider, items: null);
            isValid = await ValidateWithExternalValidators(items, items.GetType(), collectionProvider, validationContext, validationState, allowAsync, workingErrors, $"{prefix}.", cancellationToken).ConfigureAwait(false) && isValid;
            validatedObjects[items] = isValid;
        }

        return isValid;
    }

    private static IDictionary<string, string[]> MapToFinalErrorsResult(Dictionary<string, List<string>> workingErrors)
    {
        var result = new AdaptiveCapacityDictionary<string, string[]>(workingErrors.Count);
        foreach (var fieldError in workingErrors)
        {
            if (!result.ContainsKey(fieldError.Key))
            {
                result.Add(fieldError.Key, fieldError.Value.ToArray());
            }
            else
            {
                var existingFieldErrors = result[fieldError.Key];
                result[fieldError.Key] = existingFieldErrors.Concat(fieldError.Value).ToArray();
            }
        }

        return result;
    }

    private static bool ProcessValidationResults(IEnumerable<ValidationResult> validationResults, Dictionary<string, List<string>> errors, string? prefix)
    {
        var isValid = true;

        foreach (var result in validationResults)
        {
            isValid = false;
            AddValidationResult(result, errors, prefix);
        }

        return isValid;
    }

    private static void AddValidationResult(ValidationResult result, Dictionary<string, List<string>> errors, string? prefix)
    {
        var hasMemberNames = false;
        foreach (var memberName in result.MemberNames)
        {
            var key = $"{prefix}{memberName}";
            if (!errors.ContainsKey(key))
            {
                errors.Add(key, new());
            }
            errors[key].Add(result.ErrorMessage ?? "");
            hasMemberNames = true;
        }

        if (!hasMemberNames)
        {
            // Class level error message
            var key = GetClassLevelKey(prefix);
            if (!errors.ContainsKey(key))
            {
                errors.Add(key, new());
            }
            errors[key].Add(result.ErrorMessage ?? "");
        }

        static string GetClassLevelKey(string? prefix)
        {
            if (string.IsNullOrEmpty(prefix))
            {
                return "";
            }

            return prefix!.EndsWith(".", StringComparison.Ordinal)
                ? prefix.Substring(0, prefix.Length - 1)
                : prefix;
        }
    }

    private static void ProcessValidationResults(string memberName, ICollection<ValidationResult> validationResults, Dictionary<string, List<string>> errors, string? prefix)
    {
        if (validationResults.Count == 0)
        {
            return;
        }

        var key = $"{prefix}{memberName}";
        if (!errors.TryGetValue(key, out var errorsList))
        {
            errorsList = new List<string>(validationResults.Count);
            errors.Add(key, errorsList);
        }

        foreach (var result in validationResults)
        {
            errorsList.Add(result.ErrorMessage ?? "");
        }

        validationResults.Clear();
    }
}
