using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MiniValidation;

/// <summary>
/// Contains methods for performing validation operations with <see cref="Validator"/> on objects whose public properties or fields
/// are decorated with <see cref="ValidationAttribute"/>s.
/// </summary>
public static class MiniValidator
{
    private static readonly TypeDetailsCache _typeDetailsCache = TypeDetailsCache.Default;
    private static readonly IDictionary<string, string[]> _emptyErrors = new ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>());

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
    /// <param name="recurse"><c>true</c> to recursively check descendant types; if <c>false</c> only simple values directly on the target type are checked.</param>
    /// <returns><c>true</c> if <paramref name="targetType"/> has anything to validate, <c>false</c> if not.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="targetType"/> is <c>null</c>.</exception>
    public static bool RequiresValidation(Type targetType, bool recurse = true) =>
        RequiresValidation(targetType, recurse, _typeDetailsCache);

    /// <summary>
    /// Determines if the specified type has anything to validate under the supplied child suppression rules.
    /// </summary>
    /// <param name="targetType">The type to check as the root of validation.</param>
    /// <param name="recurse">Whether to check for validation on descendants.</param>
    /// <param name="options">The child validation options.</param>
    /// <returns><c>true</c> if the type or its descendants may require validation.</returns>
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

        return typeof(IValidatableObject).IsAssignableFrom(targetType)
            || typeof(IAsyncValidatableObject).IsAssignableFrom(targetType)
            || (recurse && typeof(IEnumerable).IsAssignableFrom(targetType))
            || cache.Get(targetType).Members.Any(m => m.HasValidationAttributes || recurse);
    }

    /// <summary>
    /// Validates an object using the supplied child suppression rules.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="errors">The validation errors.</param>
    /// <param name="options">The child validation options.</param>
    /// <param name="serviceProvider">The service provider for validation contexts.</param>
    /// <param name="recurse">Whether to validate descendants.</param>
    /// <param name="allowAsync">Whether to block on validators that require asynchronous execution.</param>
    /// <returns><c>true</c> if the object is valid; otherwise <c>false</c>.</returns>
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
    /// <param name="cache">The traversal metadata and suppression rules for this call.</param>
    private static bool TryValidateImpl<TTarget>(TTarget target, IServiceProvider? serviceProvider, bool recurse, bool allowAsync, out IDictionary<string, string[]> errors, TypeDetailsCache? cache = null)
    {
        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        cache ??= _typeDetailsCache;
        var targetType = target.GetType();
        if (!RequiresValidation(targetType, recurse, cache))
        {
            errors = _emptyErrors;

            // Return true for types with nothing to validate
            return true;
        }

        AsyncRequirement? asyncRequirement = null;
        if (!allowAsync)
        {
            var (members, requiresAsync) = cache.Get(targetType);
            if (requiresAsync && (target is IAsyncValidatableObject || members.Any(static m => m.HasAsyncValidationAttributes)
                || (!cache.HasCustomRules && !recurse)))
            {
                throw CreateAsyncArgumentException(targetType);
            }

            if (!cache.HasCustomRules && requiresAsync)
            {
                // Preserve the type-based rejection unless runtime suppression removes an async branch.
                asyncRequirement = new AsyncRequirement(targetType);
            }
        }

        var validatedObjects = new Dictionary<object, bool?>();
        var workingErrors = new Dictionary<string, List<string>>();

        var validateTask = TryValidateImpl(target, serviceProvider, recurse, allowAsync, workingErrors, validatedObjects, CancellationToken.None, cache, asyncRequirement);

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

        if (asyncRequirement is { SkippedAsyncBranch: false } or { HasUnresolvedBranch: true })
        {
            throw CreateAsyncArgumentException(targetType);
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
    /// Asynchronously validates an object using the supplied child suppression rules.
    /// </summary>
    /// <param name="target">The object to validate.</param>
    /// <param name="serviceProvider">The service provider for validation contexts.</param>
    /// <param name="recurse">Whether to validate descendants.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <param name="options">The child validation options.</param>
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
        if (!RequiresValidation(target.GetType(), recurse, cache))
        {
            errors = _emptyErrors;

            // Return true for types with nothing to validate
            return ValueTask.FromResult((true, errors));
        }

        var validatedObjects = new Dictionary<object, bool?>();
        var workingErrors = new Dictionary<string, List<string>>();
        var validationTask = TryValidateImpl(target, serviceProvider, recurse, allowAsync: true, workingErrors, validatedObjects, cancellationToken, cache);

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
        Dictionary<object, bool?> validatedObjects,
        CancellationToken cancellationToken,
        TypeDetailsCache cache,
        AsyncRequirement? asyncRequirement = null,
        List<ValidationResult>? validationResults = null,
        string? prefix = null,
        int currentDepth = 0,
        bool itemsRequireAsync = false)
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
        if (validatedObjects.TryGetValue(target, out var result))
        {
            // If there's a null result it means this object is the one currently being validated
            // so just skip this reference to it by returning true. If there is a result it means
            // we already validated this object as part of this validation operation.
            return !result.HasValue || result == true;
        }

        // Add current target to tracking dictionary in null (validating) state
        validatedObjects.Add(target, null);

        var (typeMembers, _) = cache.Get(targetType);

        var isValid = true;
        var membersToRecurse = recurse ? new Dictionary<MemberDetails, object>() : null;
        var validationContext = new ValidationContext(target, serviceProvider: serviceProvider, items: null);

        foreach (var member in typeMembers)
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
                bool memberIsValid;
#if NET11_0_OR_GREATER
                if (member.HasAsyncValidationAttributes)
                {
                    ThrowIfAsyncNotAllowed(allowAsync, asyncRequirement);
                    memberIsValid = await Validator.TryValidateValueAsync(memberValue, validationContext, validationResults, member.ValidationAttributes, cancellationToken).ConfigureAwait(false);
                }
                else
#endif
                {
                    memberIsValid = Validator.TryValidateValue(memberValue!, validationContext, validationResults, member.ValidationAttributes);
                }

                if (!memberIsValid)
                {
                    ProcessValidationResults(member.Name, validationResults, workingErrors, prefix);
                    isValid = false;
                }
            }

            if (!recurse || member.SkipRecursion)
            {
                continue;
            }

            if (memberValue is null || memberValueType is null)
            {
                if (asyncRequirement is not null && member.ChildRequiresAsync)
                {
                    asyncRequirement.HasUnresolvedBranch = true;
                }

                continue;
            }

            if (cache.SuppressesChildValidation(memberValueType))
            {
                if (asyncRequirement is not null && member.ChildRequiresAsync)
                {
                    asyncRequirement.SkippedAsyncBranch = true;
                }

                continue;
            }

            if (currentDepth > MaxDepth && asyncRequirement is not null && member.ChildRequiresAsync)
            {
                asyncRequirement.HasUnresolvedBranch = true;
            }

            if (member.Recurse
                 || typeof(IValidatableObject).IsAssignableFrom(memberValueType)
                 || typeof(IAsyncValidatableObject).IsAssignableFrom(memberValueType)
                 || cache.Get(memberValueType).Members.Any(m => m.Recurse))
            {
                membersToRecurse!.Add(member, memberValue);
            }
        }

        if (recurse && currentDepth <= MaxDepth)
        {
            // Validate IEnumerable
            if (target is IEnumerable targets)
            {
                RuntimeHelpers.EnsureSufficientExecutionStack();

                var validateTask = TryValidateEnumerable(targets, serviceProvider, recurse, allowAsync, workingErrors, validatedObjects, cancellationToken, cache, asyncRequirement, validationResults, prefix, currentDepth, itemsRequireAsync);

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

                        if (memberDetails.IsEnumerable && memberValue is IEnumerable memberValues)
                        {
                            var thePrefix = $"{prefix}{memberDetails.Name}";

                            var validateTask = TryValidateEnumerable(memberValues, serviceProvider, recurse, allowAsync, workingErrors, validatedObjects, cancellationToken, cache, asyncRequirement, validationResults, thePrefix, currentDepth, memberDetails.ChildRequiresAsync);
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
                        else if (!memberDetails.IsEnumerable)
                        {
                            var thePrefix = $"{prefix}{memberDetails.Name}."; // <-- Note trailing '.' here

                            var validateTask = TryValidateImpl(memberValue, serviceProvider, recurse, allowAsync, workingErrors, validatedObjects, cancellationToken, cache, asyncRequirement, validationResults, thePrefix, currentDepth + 1, memberDetails.ChildRequiresAsync);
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
        }

        // Prefer IAsyncValidatableObject.ValidateAsync over the inherited IValidatableObject.Validate, matching Validator.TryValidateObjectAsync
        if (target is IAsyncValidatableObject asyncValidatable)
        {
            ThrowIfAsyncNotAllowed(allowAsync, asyncRequirement);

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
        else if (target is IValidatableObject validatable)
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

        // Update state of target in tracking dictionary
        validatedObjects[target] = isValid;

        return isValid;

        static string GetDisplayName(MemberDetails member)
        {
            return member.DisplayAttribute?.GetName() ?? member.Name;
        }
    }

    private static void ThrowIfAsyncNotAllowed(bool taskCompleted, bool allowAsync)
    {
        if (!taskCompleted)
        {
            ThrowIfAsyncNotAllowed(allowAsync);
        }
    }

    private static void ThrowIfAsyncNotAllowed(bool allowAsync, AsyncRequirement? asyncRequirement = null)
    {
        if (!allowAsync)
        {
            if (asyncRequirement is not null)
            {
                throw CreateAsyncArgumentException(asyncRequirement.TargetType);
            }

            throw new InvalidOperationException($"An object in the validation graph requires async validation. Call the '{nameof(TryValidateAsync)}' method instead.");
        }
    }

    private static ArgumentException CreateAsyncArgumentException(Type targetType) =>
        new($"The target type {targetType.Name} requires async validation. Call the '{nameof(TryValidateAsync)}' method instead.", "target");

    private sealed class AsyncRequirement
    {
        public AsyncRequirement(Type targetType) => TargetType = targetType;

        public Type TargetType { get; }
        public bool SkippedAsyncBranch { get; set; }
        public bool HasUnresolvedBranch { get; set; }
    }

    private static async ValueTask<bool> TryValidateEnumerable(
        IEnumerable items,
        IServiceProvider? serviceProvider,
        bool recurse,
        bool allowAsync,
        Dictionary<string, List<string>> workingErrors,
        Dictionary<object, bool?> validatedObjects,
        CancellationToken cancellationToken,
        TypeDetailsCache cache,
        AsyncRequirement? asyncRequirement,
        List<ValidationResult>? validationResults,
        string? prefix = null,
        int currentDepth = 0,
        bool itemsRequireAsync = false)
    {
        var isValid = true;
        // Validate each instance in the collection
        var index = 0;
        foreach (var item in items)
        {
            if (item is null)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (cache.SuppressesChildValidation(item.GetType()))
            {
                if (asyncRequirement is not null && itemsRequireAsync)
                {
                    asyncRequirement.SkippedAsyncBranch = true;
                }

                index++;
                continue;
            }

            var itemPrefix = $"{prefix}[{index}].";

            var validateTask = TryValidateImpl(item, serviceProvider, recurse, allowAsync, workingErrors, validatedObjects, cancellationToken, cache, asyncRequirement, validationResults, itemPrefix, currentDepth + 1);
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
        if (index == 0 && asyncRequirement is not null && itemsRequireAsync)
        {
            asyncRequirement.HasUnresolvedBranch = true;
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
