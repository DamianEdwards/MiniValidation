# Use MiniValidation

MiniValidation validates objects with .NET Data Annotations. It checks public instance properties and fields, supports object-level rules, and visits nested objects and collections by default. This guide applies to .NET 10 and later.

## Choose a validation API

| API | Use it when |
| --- | --- |
| `TryValidate(model, out var errors)` | You have an instance and its rules can run synchronously. The return value tells you whether it passed. |
| `await TryValidateAsync(model, cancellationToken)` | The graph may need asynchronous validation. It also runs synchronous rules and returns an `(IsValid, Errors)` tuple. Pass the caller's cancellation token when one is available. |
| `RequiresValidation(type)` | You only have a `Type` and want to know whether it may need validation. It doesn't inspect an instance or tell you whether it is valid. |

Use the overloads that take an `IServiceProvider` if rules use `ValidationContext.GetService` or if you register [external validators](../README.md#use-external-validators). For a type probe that considers those registrations, use `RequiresValidation(type, serviceProvider)`.

Prefer `TryValidateAsync` when async rules may run. `TryValidate` can throw for a graph that requires async validation; `allowAsync: true` opts into blocking and is intended for callers that cannot be made async. See the [async validation example](../README.md#async-validation) for implementation and platform details.

## Read validation errors

Both instance APIs return errors as an `IDictionary<string, string[]>`. Each key identifies where validation failed, and its array contains the messages for that path. If validation succeeds, the dictionary is empty.

This console example produces a member error on a line item and an object-level error on the order:

```csharp
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using MiniValidation;

var order = new Order(IsConfirmed: false, Items: [new LineItem("")]);
var isValid = MiniValidator.TryValidate(order, out var errors);

Console.WriteLine(isValid);                            // False
Console.WriteLine(errors["Items[0].ProductCode"][0]);  // Enter a product code.
Console.WriteLine(errors[""][0]);                      // Confirm the order.

record Order(bool IsConfirmed, LineItem[] Items) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!IsConfirmed)
        {
            yield return new ValidationResult("Confirm the order.");
        }
    }
}

record LineItem([property: Required(ErrorMessage = "Enter a product code.")] string ProductCode);
```

By default, paths use CLR member names, with dots between members and bracketed indices for collection items. A collection passed as the root starts its item paths with an index, such as `[0].ProductCode`. An object-level result without member names uses `""` at the root and the object's path when nested (for example, `Items[0]`). If your callers expect JSON names, [pass serializer options](../README.md#use-json-property-names-in-validation-errors).

## Control recursive validation

| To skip | Use |
| --- | --- |
| All descendants for one call | Pass `recurse: false` to `TryValidate` or `TryValidateAsync`. Rules on the root and its direct members still run. |
| Descendants reached through one property or field | Put `[SkipRecursion]` on that member. Attributes on the member itself, such as `[Required]`, still run. |
| Nested objects of particular types | Set [`MiniValidationOptions.SuppressChildValidationTypes`](../README.md#skip-validation-of-nested-types). You can still validate a matching type as the root. |
| Branches visited only to discover rules on runtime subtypes | Set [`MiniValidationOptions.EnablePolymorphicTraversal`](../README.md#skip-branches-that-only-a-subtype-could-make-validatable) to `false`. This doesn't disable all recursion. |

Cycle detection avoids following a path back into an object already being validated. The static `MiniValidator.MaxDepth` setting limits recursive traversal and defaults to `32`. Neither a cycle nor reaching the depth limit adds a validation error by itself. A successful result means the rules that ran passed, not that every reachable object was checked.
