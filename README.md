# MiniValidation
A minimalistic validation library built atop the existing features in .NET's `System.ComponentModel.DataAnnotations` namespace. Adds support for single-line validation calls for public properties and fields, plus recursion with cycle detection.

Supports .NET 10 and later.

Upgrading from an earlier version? See the [v0.11 migration guide](docs/migrating-to-v0.11.md).

For measured validation costs, profiling findings, and reproduction commands, see the [performance report](docs/performance.md).

## Installation
[![Nuget](https://img.shields.io/nuget/v/MiniValidation)](https://www.nuget.org/packages/MiniValidation/)

Install the library from [NuGet](https://www.nuget.org/packages/MiniValidation):
``` console
❯ dotnet add package MiniValidation
```

### ASP.NET Core 8+ Projects
If installing into an ASP.NET Core 8+ project, consider using the [MinimalApis.Extensions](https://www.nuget.org/packages/MinimalApis.Extensions) package instead, which adds extensions specific to ASP.NET Core, including a validation endpoint filter:
``` console
❯ dotnet add package MinimalApis.Extensions
```

## Example usage

### Validate an object

```csharp
var widget = new Widget { Name = "" };

var isValid = MiniValidator.TryValidate(widget, out var errors);

class Widget
{
    [Required, MinLength(3)]
    public string Name { get; set; }

    public override string ToString() => Name;
}
```

MiniValidation also applies the default `[Required]` validation to non-nullable reference properties and fields declared with C#'s `required` modifier. The modifier alone does not add validation to nullable members or value types, and an explicit `[Required]` (including derived attributes) takes precedence.

### Use JSON property names in validation errors

Error keys use CLR member names by default. To use JSON names, pass your `System.Text.Json.JsonSerializerOptions` explicitly:

```csharp
var options = new MiniValidationOptions
{
    JsonSerializerOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
};
var isValid = MiniValidator.TryValidate(widget, out var errors, options); // "name" instead of "Name"
```

`[JsonPropertyName]` overrides `PropertyNamingPolicy`. Passing serializer options with no naming policy applies only explicit names. Nested keys use JSON names for each member (for example, `lineItems[0].productCode`). A validator-reported name is mapped only if it exactly matches a CLR member; custom paths and unknown names are left as reported. Validation messages, collection indices, and validation rules are unchanged. MiniValidation captures the naming policy when initializing its options and does not resolve serializer settings from services or use custom serialization contracts.

### Skip validation of nested types

Use `MiniValidationOptions` to avoid traversing nested objects whose types you don't control:

```csharp
var options = new MiniValidationOptions
{
    SuppressChildValidationTypes = new[] { typeof(ThirdPartyPayload) }
};
var isValid = MiniValidator.TryValidate(widget, out var errors, options);
```

Options are reusable. A configured type also matches derived types and interface implementations, including collection items. A match skips validation of the nested object and its descendants, but attributes such as `[Required]` on the parent member still run. If that member's declared type matches and it has no validation attributes, its getter is not called. A runtime-type-only match is made after reading the member. You can still validate a matching object explicitly as the root, and `[SkipRecursion]` remains available for individual members.

The built-in rules already skip common framework graphs, including delegates, reflection metadata, and known JSON/dynamic types. `Uri`, `CancellationToken`, `Stream`, and ASP.NET Core form-file and form-collection types are skipped when nested, without taking dependencies on those packages.

### Skip branches that only a subtype could make validatable

By default MiniValidation can traverse a nested member or collection to discover validation rules on runtime subtypes. If your models don't rely on this discovery, opt out:

```csharp
var options = new MiniValidationOptions { EnablePolymorphicTraversal = false };
var isValid = MiniValidator.TryValidate(widget, out var errors, options);
```

MiniValidation then uses declared member and collection element types to decide what to traverse. For example, it won't read an unannotated `object` property just to check whether its value has validation rules. Attributes on the property itself still run, and objects reached through a declared type with validation rules still use their runtime type for validation. The root uses its runtime type as before, and a collection passed directly as the root is still enumerated.

### Validate with type-level attributes

Apply a `ValidationAttribute` to a type to validate the object as a whole. On a type with these attributes, MiniValidation validates the object's properties and fields first, then its type-level attributes, then its `IValidatableObject` or `IAsyncValidatableObject` callback and any [registered external validators](#use-external-validators). If one stage fails, later stages are skipped for that object. With recursion enabled, descendants are still validated independently. Without recursion, type-level attributes still run on the root object.

An error without member names is keyed by the object's path: `""` at the root, `Child` for a nested object, or `Items[0]` for a collection item. When an attribute supplies member names, the keys are relative to the object, such as `Child.Name`.

### Validate a C# union (.NET 11+)

With recursion enabled, MiniValidation validates the active case through the union's public `Value` property. Error keys include `Value`, matching the default ASP.NET Core MVC and Minimal API validation paths. A default union with no active value has no case to validate.

```csharp
Pet pet = new Cat(null);
MiniValidator.TryValidate(new Request(pet), out var errors); // Pet.Value.Name

record Request(Pet Pet);
union Pet(Cat, int);
record Cat([property: Required] string? Name);
```

### Use services from validators

```csharp
var widget = new Widget { Name = "" };

// Get your serviceProvider from wherever makes sense
var serviceProvider = ...
var isValid = MiniValidator.TryValidate(widget, serviceProvider, out var errors);

class Widget : IValidatableObject
{
    [Required, MinLength(3)]
    public string Name { get; set; }

    public override string ToString() => Name;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var disallowedNamesService = validationContext.GetService(typeof(IDisallowedNamesService)) as IDisallowedNamesService;

        if (disallowedNamesService is null)
        {
            throw new InvalidOperationException($"Validation of {nameof(Widget)} requires an {nameof(IDisallowedNamesService)} instance.");
        }

        if (disallowedNamesService.IsDisallowedName(Name))
        {
            yield return new($"Cannot name a widget '{Name}'.", new[] { nameof(Name) });
        }
    }
}
```

### Use external validators

External validators can be resolved from the `IServiceProvider` passed to `MiniValidator`. Register one or more `IValidate<T>` services (or `IAsyncValidate<T>` services when calling `TryValidateAsync`):

```csharp
using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using MiniValidation;

var services = new ServiceCollection();
services.AddSingleton<IValidate<Widget>, WidgetValidator>();
using var serviceProvider = services.BuildServiceProvider();

var widget = new Widget { Name = "" };
var isValid = MiniValidator.TryValidate(widget, serviceProvider, out var errors);

class Widget
{
    public string? Name { get; set; }
}

class WidgetValidator : IValidate<Widget>
{
    public IEnumerable<ValidationResult> Validate(Widget target, ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(target.Name))
        {
            yield return new ValidationResult("Name is required.", new[] { nameof(Widget.Name) });
        }
    }
}
```

Register validators for the runtime type of the object being validated. Their errors are combined with attribute and self-validation errors. On a type with type-level validation attributes, registered validators run in the same final stage as `IValidatableObject` or `IAsyncValidatableObject`, so they're skipped if member or type-level attribute validation fails for that object. When recursion is enabled, registered validators also run for objects reached through public properties and fields, including collections, their elements, and the active case of a C# union. `[SkipRecursion]` prevents validation of the descendant, not validation of attributes on the member itself.

When the service provider implements `IServiceProviderIsService` (as the built-in `Microsoft.Extensions.DependencyInjection` container does), MiniValidation checks validator registrations without creating validator instances. Validators are then resolved only for objects that are actually validated. Other service providers may create validators while MiniValidation searches the object graph for registered validators.

### Async validation

Objects that implement `IAsyncValidatableObject` (and, on .NET 11+, objects with attributes derived from `AsyncValidationAttribute` on their type, properties, or fields) require async validation. Validate them with `TryValidateAsync`, which optionally accepts a `CancellationToken` that is passed to those objects and attributes:

```csharp
var widget = new Widget { Name = "Shinerizer" };

var (isValid, errors) = await MiniValidator.TryValidateAsync(widget);

class Widget : IAsyncValidatableObject
{
    [Required, MinLength(3)]
    public string Name { get; set; }

    public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var widgetsService = (IWidgetsService)validationContext.GetService(typeof(IWidgetsService))!;

        if (await widgetsService.NameExistsAsync(Name, cancellationToken))
        {
            yield return new($"A widget named '{Name}' already exists.", new[] { nameof(Name) });
        }
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        throw new NotSupportedException("Use async validation instead.");
}
```

When an object implements `IAsyncValidatableObject`, MiniValidation calls `ValidateAsync` instead of the inherited `IValidatableObject.Validate` method.

Calling `TryValidate` on an object graph that requires async validation throws unless `allowAsync: true` is passed, in which case async validation is performed synchronously by blocking on it.

### Console app

```csharp
using System.ComponentModel.DataAnnotations;
using MiniValidation;

var title = args.Length > 0 ? args[0] : "";

var widgets = new List<Widget>
{
    new Widget { Name = title },
    new WidgetWithCustomValidation { Name = title }
};

foreach (var widget in widgets)
{
    if (!MiniValidator.TryValidate(widget, out var errors))
    {
        Console.WriteLine($"{nameof(Widget)} has errors!");
        foreach (var entry in errors)
        {
            Console.WriteLine($"  {entry.Key}:");
            foreach (var error in entry.Value)
            {
                Console.WriteLine($"  - {error}");
            }
        }
    }
    else
    {
        Console.WriteLine($"{nameof(Widget)} '{widget}' is valid!");
    }
}

class Widget
{
    [Required, MinLength(3)]
    public string Name { get; set; }

    public override string ToString() => Name;
}

class WidgetWithCustomValidation : Widget, IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.Equals(Name, "Widget", StringComparison.OrdinalIgnoreCase))
        {
            yield return new($"Cannot name a widget '{Name}'.", new[] { nameof(Name) });
        }
    }
}
```

``` console
❯ widget.exe
Widget 'widget' is valid!
Widget has errors!
  Name:
  - Cannot name a widget 'widget'.

❯ widget.exe Ok
Widget has errors!
  Name:
  - The field Name must be a string or array type with a minimum length of '3'.
Widget has errors!
  Name:
  - The field Name must be a string or array type with a minimum length of '3'.

❯ widget.exe Widget
Widget 'Widget' is valid!
Widget has errors!
  Name:
  - Cannot name a widget 'Widget'.

❯ widget.exe MiniValidation
Widget 'MiniValidation' is valid!
Widget 'MiniValidation' is valid!
```

### Web app (.NET 10+)
```csharp
using System.ComponentModel.DataAnnotations;
using MiniValidation;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "Hello World");

app.MapGet("/widgets", () =>
    new[] {
        new Widget { Name = "Shinerizer" },
        new Widget { Name = "Sparklizer" }
    });

app.MapGet("/widgets/{name}", (string name) =>
    new Widget { Name = name });

app.MapPost("/widgets", (Widget widget) =>
    !MiniValidator.TryValidate(widget, out var errors)
        ? Results.ValidationProblem(errors)
        : Results.Created($"/widgets/{widget.Name}", widget));

app.MapPost("/widgets/custom-validation", (WidgetWithCustomValidation widget) =>
    !MiniValidator.TryValidate(widget, out var errors)
        ? Results.ValidationProblem(errors)
        : Results.Created($"/widgets/{widget.Name}", widget));

app.Run();

class Widget
{
    [Required, MinLength(3)]
    public string? Name { get; set; }

    public override string? ToString() => Name;
}

class WidgetWithCustomValidation : Widget, IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.Equals(Name, "Widget", StringComparison.OrdinalIgnoreCase))
        {
            yield return new($"Cannot name a widget '{Name}'.", new[] { nameof(Name) });
        }
    }
}
```
