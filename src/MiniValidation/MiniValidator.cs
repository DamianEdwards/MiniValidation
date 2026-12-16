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
    private static readonly TypeDetailsCache _typeDetailsCache = TypeDetailsCache.Default;
    private static readonly IDictionary<string, string[]> _emptyErrors = new ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>());
    private static readonly ConcurrentDictionary<Type, ExternalValidateDelegate> _externalValidateDelegates = new();
    private static readonly ConcurrentDictionary<Type, ExternalValidateAsyncDelegate> _externalValidateAsyncDelegates = new();
    private static readonly ConcurrentDictionary<Type, Type> _validateServiceTypes = new();
    private static readonly ConcurrentDictionary<Type, Type> _asyncValidateServiceTypes = new();
    private static readonly ConcurrentDictionary<Type, Type> _enumerableServiceTypes = new();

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
    public static bool RequiresValidation(Type targetType, bool recurse = true) =>
        RequiresValidation(targetType, recurse, _typeDetailsCache);

    /// <summary>
    /// Determines whether the root type has anything to validate under the supplied traversal options.
    /// </summary>
    /// <param name="targetType">The type to check as the root of validation.</param>
    /// <param name="recurse">Whether to check for validation on descendants.</param>
    /// <param name="options">The validation options.</param>
    /// <returns>Whether the type or its descendants may require validation.</returns>
    public static bool RequiresValidation(Type targetType, bool recurse, MiniValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return RequiresValidation(targetType, recurse, options.Cache);
    }

    private static bool RequiresValidation(Type targetType, bool recurse, TypeDetailsCache cache)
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

        return RequiresValidation(cache.GetRoot(targetType), recurse, cache);
    }

    private static bool RequiresValidation(TypeRootDetails root, bool recurse, TypeDetailsCache cache)
    {
        if (!root.TryGetRequiresValidation(recurse, out var requiresValidation))
        {
            requiresValidation = ComputeRequiresValidation(root, recurse, cache);
            root.SetRequiresValidation(recurse, requiresValidation);
        }

        return requiresValidation;
    }

    private static bool ComputeRequiresValidation(TypeRootDetails root, bool recurse, TypeDetailsCache cache)
    {
        if (root.IsValidatableObject || root.IsAsyncValidatableObject || (recurse && root.IsEnumerable))
        {
            return true;
        }

        var details = root.Details;
        if (details.HasValidationAttributes || details.HasMemberValidationAttributes)
        {
            return true;
        }

        if (!recurse)
        {
            return false;
        }

        if (cache.EnablePolymorphicTraversal)
        {
            return details.Members.Length > 0;
        }

        foreach (var member in details.Members)
        {
            if (!member.SkipRecursion && cache.HasDeclaredValidation(member.Type))
            {
                return true;
            }
        }

        foreach (var member in details.ExternalCandidates)
        {
            if (cache.HasDeclaredValidation(member.Type))
            {
                return true;
            }
        }

        return false;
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
    /// Validates an object using the supplied validation options.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="errors">The validation errors.</param>
    /// <param name="options">The validation options.</param>
    /// <param name="serviceProvider">The service provider for validation contexts and external validators.</param>
    /// <param name="recurse">Whether to validate descendants.</param>
    /// <param name="allowAsync">Whether to block on validators that require asynchronous execution.</param>
    /// <returns>Whether the object is valid.</returns>
    public static bool TryValidate<TTarget>(TTarget target, out IDictionary<string, string[]> errors, MiniValidationOptions options,
        IServiceProvider? serviceProvider = null, bool recurse = true, bool allowAsync = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TryValidateImpl(target, serviceProvider, recurse, allowAsync, out errors, options.Cache);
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
    /// <param name="cache">The traversal metadata and suppression rules for this call.</param>
    private static bool TryValidateImpl<TTarget>(TTarget target, IServiceProvider? serviceProvider, bool recurse, bool allowAsync, out IDictionary<string, string[]> errors, TypeDetailsCache? cache = null)
    {
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        cache ??= _typeDetailsCache;
        var targetType = target.GetType();
        var root = cache.GetRoot(targetType);
        if (serviceProvider is null && !RequiresValidation(root, recurse, cache))
        {
            errors = _emptyErrors;

            // Return true for types with nothing to validate
            return true;
        }

        var typeDetails = root.Details;
        if (!allowAsync && (typeDetails.HasAsyncValidationAttributes
            || target is IAsyncValidatableObject
            || typeDetails.HasMemberAsyncValidationAttributes))
        {
            throw CreateAsyncArgumentException(targetType);
        }

        // Defer declared descendant requirements until runtime suppression has had a chance to skip them.
        var validationState = new ValidationState(cache)
        {
            DeclaredAsyncTarget = !allowAsync && recurse && !cache.HasCustomChildSuppression && typeDetails.RequiresAsync ? targetType : null
        };

        var validateTask = TryValidateImpl(target, serviceProvider, recurse, allowAsync, validationState, CancellationToken.None);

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

        if (validationState.DeclaredAsyncTarget is not null
            && (!validationState.SkippedAsyncBranch || validationState.HasUnresolvedAsyncBranch))
        {
            throw CreateAsyncArgumentException(targetType);
        }

        errors = MapToFinalErrorsResult(validationState.Errors);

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
    /// Asynchronously validates an object using the supplied validation options.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider for validation contexts and external validators.</param>
    /// <param name="recurse">Whether to validate descendants.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <param name="options">The validation options.</param>
    /// <returns>Whether the object is valid and any validation errors.</returns>
    public static ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> TryValidateAsync<TTarget>(TTarget target,
        IServiceProvider? serviceProvider, bool recurse, CancellationToken cancellationToken, MiniValidationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return TryValidateImplAsync(target, serviceProvider, recurse, cancellationToken, options.Cache);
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
    /// <param name="cache">The traversal metadata and suppression rules for this call.</param>
    private static ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> TryValidateImplAsync<TTarget>(TTarget target, IServiceProvider? serviceProvider, bool recurse, CancellationToken cancellationToken, TypeDetailsCache? cache = null)
    {
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        IDictionary<string, string[]>? errors;

        cache ??= _typeDetailsCache;
        if (serviceProvider is null && !RequiresValidation(target.GetType(), recurse, cache))
        {
            errors = _emptyErrors;

            // Return true for types with nothing to validate
            return ValueTask.FromResult((true, errors));
        }

        var validationState = new ValidationState(cache);
        var validationTask = TryValidateImpl(target, serviceProvider, recurse, allowAsync: true, validationState, cancellationToken);

        if (validationTask.IsCompleted)
        {
            var isValid = validationTask.GetAwaiter().GetResult();
            errors = MapToFinalErrorsResult(validationState.Errors);

            return ValueTask.FromResult((isValid, errors));
        }

        // Handle async completion
        return HandleTryValidateAsyncResult(validationTask, validationState);
    }

    private static async ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> HandleTryValidateAsyncResult(ValueTask<bool> validationTask, ValidationState validationState)
    {
        var isValid = await validationTask.ConfigureAwait(false);

        var errors = MapToFinalErrorsResult(validationState.Errors);

        return (isValid, errors);
    }

    private static async ValueTask<bool> TryValidateImpl(
        object target,
        IServiceProvider? serviceProvider,
        bool recurse,
        bool allowAsync,
        ValidationState validationState,
        CancellationToken cancellationToken,
        ErrorPrefix prefix = default,
        int currentDepth = 0,
        bool enumerablePrefix = false,
        bool itemsRequireAsync = false,
        Type? declaredType = null)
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

        var cache = validationState.Cache;
        var enablePolymorphicTraversal = cache.EnablePolymorphicTraversal;
        var typeDetails = cache.Get(targetType);
        var errorNames = cache.GetErrorNames(targetType);

        var isValid = true;
        // Pending members are collected in declaration order; contexts are only created when a validation stage needs one.
        List<KeyValuePair<MemberDetails, object>>? membersToRecurse = null;
        ValidationContext? validationContext = null;

        foreach (var member in typeDetails.Members)
        {
            var declaredRecurse = !enablePolymorphicTraversal && recurse && !member.SkipRecursion
                && RequiresDeclaredChildValidation(member.Type, serviceProvider, validationState);

            // Skip members that don't have validation attributes if we're not recursing
            if (!(member.HasValidationAttributes || (enablePolymorphicTraversal ? recurse : declaredRecurse)))
            {
                continue;
            }

            var memberValue = member.GetValue(target);
            var memberValueType = memberValue?.GetType();

            if (member.HasValidationAttributes)
            {
                validationContext ??= new ValidationContext(target, serviceProvider: serviceProvider, items: null);
                validationContext.MemberName = member.Name;
                validationContext.DisplayName = GetDisplayName(member);
                var memberIsValid = await TryValidateAttributes(memberValue, validationContext, validationState, member.ValidationAttributes,
                    member.HasAsyncValidationAttributes, allowAsync, cancellationToken, validationState.DeclaredAsyncTarget).ConfigureAwait(false);

                if (!memberIsValid)
                {
                    ProcessValidationResults(GetErrorName(member.Name, errorNames), validationState.AttributeResults, validationState, prefix);
                    isValid = false;
                }
            }

            if (!recurse || member.SkipRecursion || (!enablePolymorphicTraversal && !declaredRecurse))
            {
                continue;
            }

            var trackAsyncBranch = validationState.DeclaredAsyncTarget is not null && member.ChildRequiresAsync;
            if (memberValue is null || memberValueType is null)
            {
                validationState.HasUnresolvedAsyncBranch |= trackAsyncBranch;
                continue;
            }

            if (cache.SuppressesChildValidation(memberValueType))
            {
                validationState.SkippedAsyncBranch |= trackAsyncBranch;
                continue;
            }

            if (currentDepth > MaxDepth)
            {
                validationState.HasUnresolvedAsyncBranch |= trackAsyncBranch;
            }

            if (declaredRecurse || member.Recurse
                 || typeof(IValidatableObject).IsAssignableFrom(memberValueType)
                 || typeof(IAsyncValidatableObject).IsAssignableFrom(memberValueType)
                 || HasRecursiveValidation(memberValueType, cache)
                 || (serviceProvider is not null && currentDepth <= MaxDepth
                     && RequiresExternalValidation(memberValueType, serviceProvider, recurse: true, new HashSet<Type>(), validationState)))
            {
                (membersToRecurse ??= new(Math.Min(4, typeDetails.Members.Length + typeDetails.ExternalCandidates.Length))).Add(new(member, memberValue));
            }
        }

        // Short-circuit only the local validation stages on types with type attributes, not the recursive traversal.
        var runObjectCallback = true;
        if (typeDetails.HasValidationAttributes)
        {
            if (isValid)
            {
                if (validationContext is null || validationContext.MemberName is not null)
                {
                    validationContext = new ValidationContext(target, serviceProvider: serviceProvider, items: null);
                }

                isValid = await TryValidateAttributes(target, validationContext, validationState, typeDetails.ValidationAttributes,
                    typeDetails.HasAsyncValidationAttributes, allowAsync, cancellationToken, validationState.DeclaredAsyncTarget).ConfigureAwait(false);
                if (!isValid)
                {
                    ProcessValidationResults(validationState.AttributeResults, validationState, prefix, errorNames);
                    validationState.AttributeResults.Clear();
                }
            }

            runObjectCallback = isValid;
        }

        if (recurse && currentDepth <= MaxDepth)
        {
            if (serviceProvider is not null || !enablePolymorphicTraversal)
            {
                foreach (var member in typeDetails.ExternalCandidates)
                {
                    if (!(enablePolymorphicTraversal
                        ? serviceProvider is not null && RequiresExternalValidation(member.Type, serviceProvider, recurse: true, new HashSet<Type>(), validationState)
                        : RequiresDeclaredChildValidation(member.Type, serviceProvider, validationState)))
                    {
                        continue;
                    }

                    var trackAsyncBranch = !enablePolymorphicTraversal
                        && validationState.DeclaredAsyncTarget is not null && member.ChildRequiresAsync;
                    if (member.GetValue(target) is not { } memberValue)
                    {
                        validationState.HasUnresolvedAsyncBranch |= trackAsyncBranch;
                    }
                    else if (cache.SuppressesChildValidation(memberValue.GetType()))
                    {
                        validationState.SkippedAsyncBranch |= trackAsyncBranch;
                    }
                    else
                    {
                        (membersToRecurse ??= new(Math.Min(4, typeDetails.Members.Length + typeDetails.ExternalCandidates.Length))).Add(new(member, memberValue));
                    }
                }
            }

            if (membersToRecurse is not null || target is IEnumerable)
            {
                // Share one path node between all children of this object.
                prefix = prefix.Materialize();
            }

            // Validate IEnumerable
            var declaredItemType = declaredType is null ? null : cache.GetDeclaredElementType(declaredType);
            if (target is IEnumerable targets
                && (declaredType is null || (declaredItemType is not null
                    && RequiresDeclaredChildValidation(declaredItemType, serviceProvider, validationState))))
            {
                RuntimeHelpers.EnsureSufficientExecutionStack();

                var validateTask = TryValidateEnumerable(targets, serviceProvider, recurse, allowAsync, validationState, cancellationToken, enumerablePrefix ? prefix.WithoutTrailingDot() : prefix, currentDepth, itemsRequireAsync: itemsRequireAsync, declaredItemType: declaredItemType);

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
            if (membersToRecurse is not null)
            {
                foreach (var member in membersToRecurse)
                {
                    var memberDetails = member.Key;
                    var memberValue = member.Value;

                    if (memberValue != null)
                    {
                        RuntimeHelpers.EnsureSufficientExecutionStack();

                        var memberPrefix = prefix.Append(GetErrorName(memberDetails.Name, errorNames));
                        ValueTask<bool> validateTask;
                        if (!enablePolymorphicTraversal)
                        {
                            var isDeclaredEnumerable = cache.GetDeclaredElementType(memberDetails.Type) is not null;
                            validateTask = TryValidateImpl(memberValue, serviceProvider, recurse, allowAsync, validationState, cancellationToken,
                                memberPrefix.WithDot(), isDeclaredEnumerable ? currentDepth : currentDepth + 1,
                                enumerablePrefix: isDeclaredEnumerable,
                                itemsRequireAsync: memberDetails.ChildRequiresAsync, declaredType: memberDetails.Type);
                        }
                        else if (memberDetails.IsEnumerable && memberValue is IEnumerable memberValues)
                        {
                            // Collections with type attributes validate themselves, including registered validators, in TryValidateImpl.
                            validateTask = cache.Get(memberValue.GetType()).HasValidationAttributes
                                ? TryValidateImpl(memberValue, serviceProvider, recurse, allowAsync, validationState, cancellationToken, memberPrefix.WithDot(), currentDepth, enumerablePrefix: true, itemsRequireAsync: memberDetails.ChildRequiresAsync)
                                : TryValidateEnumerable(memberValues, serviceProvider, recurse, allowAsync, validationState, cancellationToken, memberPrefix, currentDepth, validateCollection: true, itemsRequireAsync: memberDetails.ChildRequiresAsync);
                        }
                        else
                        {
                            validateTask = TryValidateImpl(memberValue, serviceProvider, recurse, allowAsync, validationState, cancellationToken, memberPrefix.WithDot(), currentDepth + 1,
                                enumerablePrefix: memberValue is IEnumerable && cache.Get(memberValue.GetType()).HasValidationAttributes,
                                itemsRequireAsync: memberDetails.ChildRequiresAsync);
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
            ThrowIfAsyncNotAllowed(allowAsync, validationState.DeclaredAsyncTarget);

            // Reset validation context
            validationContext ??= new ValidationContext(target, serviceProvider: serviceProvider, items: null);
            validationContext.MemberName = null;
            validationContext.DisplayName = validationContext.ObjectType.Name;

            var validatableResults = asyncValidatable.ValidateAsync(validationContext, cancellationToken);
            if (validatableResults is not null)
            {
                await foreach (var validatableResult in validatableResults.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    AddValidationResult(validatableResult, validationState, prefix, errorNames);
                    isValid = false;
                }
            }
        }
        else if (runObjectCallback && target is IValidatableObject validatable)
        {
            // Reset validation context
            validationContext ??= new ValidationContext(target, serviceProvider: serviceProvider, items: null);
            validationContext.MemberName = null;
            validationContext.DisplayName = validationContext.ObjectType.Name;

            var validatableResults = validatable.Validate(validationContext);
            if (validatableResults is not null)
            {
                isValid = ProcessValidationResults(validatableResults, validationState, prefix, errorNames) && isValid;
            }
        }

        // Registered validators belong to the object-callback stage, so failed type-attribute stages skip them too.
        if (runObjectCallback && serviceProvider is not null)
        {
            isValid = await ValidateWithExternalValidators(target, targetType, serviceProvider, validationContext ?? new ValidationContext(target, serviceProvider: serviceProvider, items: null), validationState, allowAsync, prefix, cancellationToken).ConfigureAwait(false) && isValid;
        }

        // Update state of target in tracking dictionary
        validatedObjects[target] = isValid;

        return isValid;

        static string GetDisplayName(MemberDetails member)
        {
            return member.DisplayAttribute?.GetName() ?? member.Name;
        }
    }

    private static bool HasRecursiveValidation(Type type, TypeDetailsCache cache)
    {
        var details = cache.Get(type);
        return details.HasValidationAttributes || details.HasRecursiveMembers;
    }

    private static bool RequiresDeclaredChildValidation(Type type, IServiceProvider? serviceProvider, ValidationState state) =>
        state.Cache.HasDeclaredValidation(type)
        || (serviceProvider is not null && !state.Cache.SuppressesChildValidation(type)
            && RequiresExternalValidation(type, serviceProvider, recurse: true, new HashSet<Type>(), state));

    private static ValueTask<bool> TryValidateAttributes(
        object? value, ValidationContext context, ValidationState validationState, ValidationAttribute[] attributes,
        bool hasAsyncAttributes, bool allowAsync, CancellationToken cancellationToken, Type? declaredAsyncTarget)
    {
#if NET11_0_OR_GREATER
        if (hasAsyncAttributes)
        {
            ThrowIfAsyncNotAllowed(allowAsync, declaredAsyncTarget);
            return new(Validator.TryValidateValueAsync(value, context, validationState.AttributeResults, attributes, cancellationToken));
        }
#endif
        // Keep Validator's required-first short circuit without its intermediate error collection.
        RequiredAttribute? required = null;
        foreach (var attribute in attributes)
        {
            if (attribute is RequiredAttribute requiredAttribute)
            {
                required = requiredAttribute;
                if (required.GetValidationResult(value, context) is { } requiredResult)
                {
                    validationState.AttributeResults.Add(requiredResult);
                    return ValueTask.FromResult(false);
                }
                break;
            }
        }

        var isValid = true;
        foreach (var attribute in attributes)
        {
            if (attribute != required && attribute.GetValidationResult(value, context) is { } result)
            {
                validationState.AttributeResults.Add(result);
                isValid = false;
            }
        }
        return ValueTask.FromResult(isValid);
    }

    private static void ThrowIfAsyncNotAllowed(bool taskCompleted, bool allowAsync)
    {
        if (!taskCompleted)
        {
            ThrowIfAsyncNotAllowed(allowAsync);
        }
    }

    private static void ThrowIfAsyncNotAllowed(bool allowAsync, Type? declaredAsyncTarget = null)
    {
        if (!allowAsync)
        {
            if (declaredAsyncTarget is not null)
            {
                throw CreateAsyncArgumentException(declaredAsyncTarget);
            }

            throw new InvalidOperationException($"An object in the validation graph requires async validation. Call the '{nameof(TryValidateAsync)}' method instead.");
        }
    }

    private static ArgumentException CreateAsyncArgumentException(Type targetType) =>
        new($"The target type {targetType.Name} requires async validation. Call the '{nameof(TryValidateAsync)}' method instead.", "target");

    private static async ValueTask<bool> ValidateWithExternalValidators(
        object target, Type targetType, IServiceProvider serviceProvider, ValidationContext validationContext,
        ValidationState validationState, bool allowAsync, ErrorPrefix prefix, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        validationContext.MemberName = null;
        validationContext.DisplayName = validationContext.ObjectType.Name;
        var errorNames = validationState.Cache.GetErrorNames(targetType);

        var externalResults = ValidateExternal(target, targetType, serviceProvider, validationContext, validationState);
        var isValid = externalResults is null || ProcessValidationResults(externalResults, validationState, prefix, errorNames);

        var externalAsyncResults = await ValidateExternalAsync(target, targetType, serviceProvider, validationContext, validationState, allowAsync, cancellationToken).ConfigureAwait(false);
        return (externalAsyncResults is null || ProcessValidationResults(externalAsyncResults, validationState, prefix, errorNames)) && isValid;
    }

    private static IEnumerable<ValidationResult>? ValidateExternal(object target, Type targetType, IServiceProvider serviceProvider, ValidationContext validationContext, ValidationState validationState)
    {
        var validatorServiceType = GetValidateServiceType(targetType);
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

        var validatorServiceType = GetAsyncValidateServiceType(targetType);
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

    private static Type GetValidateServiceType(Type targetType) =>
        _validateServiceTypes.GetOrAdd(targetType, static type => typeof(IValidate<>).MakeGenericType(type));

    private static Type GetAsyncValidateServiceType(Type targetType) =>
        _asyncValidateServiceTypes.GetOrAdd(targetType, static type => typeof(IAsyncValidate<>).MakeGenericType(type));

    private static Type GetEnumerableServiceType(Type serviceType) =>
        _enumerableServiceTypes.GetOrAdd(serviceType, static type => typeof(IEnumerable<>).MakeGenericType(type));

    private static List<object>? GetExternalValidators(IServiceProvider serviceProvider, Type validatorServiceType)
    {
        var enumerableServiceType = GetEnumerableServiceType(validatorServiceType);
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

        if (HasValidators(GetValidateServiceType(targetType))
            || HasValidators(GetAsyncValidateServiceType(targetType)))
        {
            return true;
        }

        if (!recurse)
        {
            return false;
        }

        var cache = validationState?.Cache ?? _typeDetailsCache;
        var enumerableType = TypeDetailsCache.GetExternalEnumerableType(targetType);
        if (enumerableType is not null
            && !cache.SuppressesChildValidation(enumerableType)
            && ((cache.EnablePolymorphicTraversal && !enumerableType.IsSealed)
                || RequiresExternalValidation(enumerableType, serviceProvider, recurse, visited, validationState)))
        {
            return true;
        }

        var typeDetails = cache.Get(targetType);
        foreach (var member in typeDetails.Members)
        {
            if (!member.SkipRecursion && RequiresExternalValidation(member.Type, serviceProvider, recurse, visited, validationState))
            {
                return true;
            }
        }

        foreach (var member in typeDetails.ExternalCandidates)
        {
            if (RequiresExternalValidation(member.Type, serviceProvider, recurse, visited, validationState))
            {
                return true;
            }
        }

        return false;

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
        private List<ValidationResult>? _attributeResults;

        public ValidationState(TypeDetailsCache cache) => Cache = cache;

        public TypeDetailsCache Cache { get; }
        public Type? DeclaredAsyncTarget { get; init; }
        public bool SkippedAsyncBranch { get; set; }
        public bool HasUnresolvedAsyncBranch { get; set; }

        public Dictionary<object, bool?> ValidatedObjects { get; } = new();

        // Created on the first error so valid graphs do not allocate an error map.
        public Dictionary<string, List<string>>? Errors { get; private set; }

        public Dictionary<string, List<string>> GetOrCreateErrors() => Errors ??= new();

        public List<ValidationResult> AttributeResults => _attributeResults ??= new();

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
        ValidationState validationState,
        CancellationToken cancellationToken,
        ErrorPrefix prefix = default,
        int currentDepth = 0,
        bool validateCollection = false,
        bool itemsRequireAsync = false,
        Type? declaredItemType = null)
    {
        var validatedObjects = validationState.ValidatedObjects;
        var collectionProvider = serviceProvider is not null && validateCollection && !validationState.Cache.SuppressesChildValidation(items.GetType())
            ? serviceProvider
            : null;
        if (collectionProvider is not null && !validatedObjects.TryAdd(items, null))
        {
            return validatedObjects[items] != false;
        }

        var isValid = true;
        var cache = validationState.Cache;
        var itemsAreDeclaredEnumerable = declaredItemType is not null && cache.GetDeclaredElementType(declaredItemType) is not null;
        // Validate each instance in the collection
        var index = 0;
        foreach (var item in items)
        {
            if (item is null)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (validationState.Cache.SuppressesChildValidation(item.GetType()))
            {
                validationState.SkippedAsyncBranch |= validationState.DeclaredAsyncTarget is not null && itemsRequireAsync;
                index++;
                continue;
            }

            prefix = prefix.Materialize();
            var itemPrefix = prefix.AppendIndex(index).WithDot();
            var validateTask = TryValidateImpl(item, serviceProvider, recurse, allowAsync, validationState, cancellationToken,
                itemPrefix, currentDepth + 1,
                enumerablePrefix: itemsAreDeclaredEnumerable,
                declaredType: declaredItemType);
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

        if (index == 0)
        {
            validationState.HasUnresolvedAsyncBranch |= validationState.DeclaredAsyncTarget is not null && itemsRequireAsync;
        }

        if (collectionProvider is not null)
        {
            var validationContext = new ValidationContext(items, serviceProvider: collectionProvider, items: null);
            isValid = await ValidateWithExternalValidators(items, items.GetType(), collectionProvider, validationContext, validationState, allowAsync, prefix.WithDot(), cancellationToken).ConfigureAwait(false) && isValid;
            validatedObjects[items] = isValid;
        }

        return isValid;
    }

    private static IDictionary<string, string[]> MapToFinalErrorsResult(Dictionary<string, List<string>>? workingErrors)
    {
        if (workingErrors is null)
        {
            // Callers may mutate the returned dictionary, so every call gets its own instance.
            return new AdaptiveCapacityDictionary<string, string[]>(0);
        }

        // Working error keys are already unique under the same ordinal comparer.
        var result = new AdaptiveCapacityDictionary<string, string[]>(workingErrors.Count);
        foreach (var fieldError in workingErrors)
        {
            result.Add(fieldError.Key, fieldError.Value.ToArray());
        }

        return result;
    }

    private static string GetErrorName(string memberName, Dictionary<string, string>? errorNames) =>
        errorNames is not null && errorNames.TryGetValue(memberName, out var name) ? name : memberName;

    private static bool ProcessValidationResults(IEnumerable<ValidationResult> validationResults, ValidationState validationState, ErrorPrefix prefix,
        Dictionary<string, string>? errorNames)
    {
        var isValid = true;

        foreach (var result in validationResults)
        {
            isValid = false;
            AddValidationResult(result, validationState, prefix, errorNames);
        }

        return isValid;
    }

    private static void AddValidationResult(ValidationResult result, ValidationState validationState, ErrorPrefix prefix,
        Dictionary<string, string>? errorNames)
    {
        var errors = validationState.GetOrCreateErrors();
        var errorMessage = result.ErrorMessage ?? "";
        var hasMemberNames = false;
        string? prefixText = null;
        foreach (var memberName in result.MemberNames)
        {
            prefixText ??= prefix.ToString();
            AddError(errors, string.Concat(prefixText, GetErrorName(memberName ?? "", errorNames)), errorMessage);
            hasMemberNames = true;
        }

        if (!hasMemberNames)
        {
            // Class level error message
            AddError(errors, prefix.GetClassLevelKey(), errorMessage);
        }

        static void AddError(Dictionary<string, List<string>> errors, string key, string errorMessage)
        {
            if (!errors.TryGetValue(key, out var errorsList))
            {
                errorsList = new List<string>();
                errors.Add(key, errorsList);
            }

            errorsList.Add(errorMessage);
        }
    }

    private static void ProcessValidationResults(string memberName, List<ValidationResult> validationResults, ValidationState validationState, ErrorPrefix prefix)
    {
        if (validationResults.Count == 0)
        {
            return;
        }

        var errors = validationState.GetOrCreateErrors();
        var key = prefix.Combine(memberName);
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

    /// <summary>
    /// An error key prefix that is only rendered to a string when an error is recorded.
    /// </summary>
    /// <remarks>
    /// Represents the string <c>{parent}{dots before}{segment}{trailing dots}</c>, where the segment is a member name or <c>[index]</c>.
    /// The final segment stays pending so leaf objects can be validated without allocating a path node.
    /// </remarks>
    private readonly struct ErrorPrefix
    {
        private readonly ValidationPath? _parent;
        private readonly string? _name;
        // Stores index + 1 so the default value represents an empty root prefix.
        private readonly int _indexPlusOne;
        private readonly int _dotsBefore;
        private readonly int _trailingDots;

        private ErrorPrefix(ValidationPath? parent, string? name, int indexPlusOne, int dotsBefore, int trailingDots)
        {
            _parent = parent;
            _name = name;
            _indexPlusOne = indexPlusOne;
            _dotsBefore = dotsBefore;
            _trailingDots = trailingDots;
        }

        private bool HasSegment => _name is not null || _indexPlusOne > 0;

        public ErrorPrefix Append(string name)
        {
            var parent = Materialize();
            return new(parent._parent, name, 0, parent._trailingDots, 0);
        }

        public ErrorPrefix AppendIndex(int index)
        {
            var parent = Materialize();
            return new(parent._parent, null, index + 1, parent._trailingDots, 0);
        }

        public ErrorPrefix WithDot() => new(_parent, _name, _indexPlusOne, _dotsBefore, _trailingDots + 1);

        // Only used where the prefix is known to end with a dot appended by WithDot.
        public ErrorPrefix WithoutTrailingDot() => new(_parent, _name, _indexPlusOne, _dotsBefore, _trailingDots - 1);

        /// <summary>
        /// Moves the pending segment into a shared path node so multiple children can reference it.
        /// </summary>
        public ErrorPrefix Materialize() =>
            HasSegment ? new(new ValidationPath(_parent, _name, _indexPlusOne - 1, _dotsBefore), null, 0, 0, _trailingDots) : this;

        public string Combine(string name) => string.Concat(ToString(), name);

        public string GetClassLevelKey()
        {
            if (_trailingDots > 0)
            {
                return WithoutTrailingDot().ToString();
            }

            var prefix = ToString();
            return prefix.EndsWith(".", StringComparison.Ordinal)
                ? prefix.Substring(0, prefix.Length - 1)
                : prefix;
        }

        public override string ToString()
        {
            var parentText = _parent?.ToString() ?? "";
            if (!HasSegment)
            {
                return _trailingDots == 0 ? parentText : string.Concat(parentText, ValidationPath.Dots(_trailingDots));
            }

            return ValidationPath.Render(parentText, _dotsBefore, _name, _indexPlusOne - 1, _trailingDots);
        }
    }

    private sealed class ValidationPath
    {
        private readonly ValidationPath? _parent;
        private readonly string? _name;
        private readonly int _index;
        private readonly int _dotsBefore;
        private string? _text;

        public ValidationPath(ValidationPath? parent, string? name, int index, int dotsBefore)
        {
            _parent = parent;
            _name = name;
            _index = index;
            _dotsBefore = dotsBefore;
        }

        public override string ToString() => _text ??= Render(_parent?.ToString() ?? "", _dotsBefore, _name, _index, trailingDots: 0);

        public static string Render(string parentText, int dotsBefore, string? name, int index, int trailingDots)
        {
            var segment = name ?? $"[{index}]";
            return trailingDots == 0
                ? string.Concat(parentText, Dots(dotsBefore), segment)
                : string.Concat(parentText, Dots(dotsBefore), segment, Dots(trailingDots));
        }

        public static string Dots(int count) => count switch
        {
            0 => "",
            1 => ".",
            _ => new string('.', count)
        };
    }
}