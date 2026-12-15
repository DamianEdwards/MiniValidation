# Migrate to MiniValidation v0.11

This guide covers upgrading from MiniValidation v0.10.0 or earlier to v0.11.0. The upgrade requires .NET 10 or later. If you implement async self-validation, you'll also need to update your models. Even if your code compiles unchanged, review the new validation rules: some objects that used to pass can now produce errors.

## 1. Retarget your projects before updating the package

v0.11.0 ships `net10.0` and `net11.0` assets. It no longer ships `netstandard2.0` or `net8.0` assets. Retarget projects that reference MiniValidation to `net10.0` or later before upgrading. If a multi-targeted library still needs to support older frameworks, keep its MiniValidation reference on a compatible earlier version for those targets (for example, v0.10.0).

## 2. Update async validators and callers

On .NET 10, implement `MiniValidation.IAsyncValidatableObject`. On .NET 11 or later, use `System.ComponentModel.DataAnnotations.IAsyncValidatableObject` instead; the MiniValidation interface isn't defined for those targets. If you multi-target .NET 10 and .NET 11, you can use the unqualified `IAsyncValidatableObject` name with both namespaces imported.

Replace `Task<IEnumerable<ValidationResult>> ValidateAsync(ValidationContext validationContext)` with `IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, CancellationToken cancellationToken = default)`. In an `async` iterator, annotate the token with `[EnumeratorCancellation]` (from `System.Runtime.CompilerServices`), pass it to cancellable operations, and `yield return` each failed result instead of returning a collection. An empty stream means validation succeeded.

The interface now extends `IValidatableObject`, so also implement `IEnumerable<ValidationResult> Validate(ValidationContext validationContext)` if your type doesn't already. MiniValidation uses `ValidateAsync` rather than `Validate` for these objects. Other callers, such as `Validator.TryValidateObject`, can still call the synchronous method. See the [async validation example](../README.md#async-validation).

Prefer `TryValidateAsync` for any object graph that requires async validation. `TryValidate` can throw even if the async work would finish synchronously. If a caller can't be made async, `allowAsync: true` explicitly opts into blocking on async validation.

`TryValidateAsync` now takes an optional `CancellationToken` on every overload and returns `ValueTask`. Existing direct `await` calls still work. Rebuild callers against the new signatures; update method-group delegates to accept the token or wrap the call in a lambda. If a caller needs a `Task` (for example, for `Task.WhenAll`), use `.AsTask()`.

```csharp
var (isValid, errors) = await MiniValidator.TryValidateAsync(model, cancellationToken);
```

## 3. Review changes to validation results

| Feature | What to review |
| --- | --- |
| Public instance fields | Attributes on fields now run, and recursive validation can visit field values and their collection elements. Use `[SkipRecursion]` on a field to skip its descendants without disabling validation attributes on the field itself. |
| C# `required` members | Non-nullable reference properties and fields declared `required` now get default `[Required]` validation, which rejects null, empty, and whitespace-only strings. An explicit `[Required]` takes precedence. `required` alone doesn't add validation to nullable members or value types. If a member must be initialized but can legitimately be null, declare it nullable. |
| Type-level validation attributes | Attributes on the type now run even for a root validated with `recurse: false`. For an object with type-level attributes, member validation runs first, then type-level attributes, then self-validation and external validators. A failing stage skips later stages for that object, not validation of its descendants. Errors without member names use the object's path (empty at the root, or e.g. `Items[0]`); named errors use paths such as `Items[0].Name`. |
| Async attributes (.NET 11+) | `AsyncValidationAttribute` is supported on types, properties, and fields. Use `TryValidateAsync` for models that use it, and pass a cancellation token when one is available. |
| C# unions (.NET 11+) | Recursive validation visits the active case through `Value`. For example, a failure on the active case's `Name` can be keyed as `Pet.Value.Name`. A default union with no active case has nothing to visit. |

Review tests and API clients that depend on which objects pass, which callbacks run, or the exact keys in the validation error dictionary.

## 4. Opt in to external validators

You can now put validation rules in separate classes. Register `IValidate<T>` for synchronous validation or `IAsyncValidate<T>` for asynchronous validation, where `T` is the object's **runtime type**, then pass the service provider to `TryValidate` or `TryValidateAsync` as appropriate. With recursion enabled, registrations can also apply to nested objects and collection elements.

If your code uses `RequiresValidation` to decide whether to validate, switch to `RequiresValidation(type, serviceProvider)` so it can consider external validators. See the [dependency injection registration example](../README.md#use-external-validators).
