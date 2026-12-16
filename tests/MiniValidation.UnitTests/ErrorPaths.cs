using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace MiniValidation.UnitTests;

public class ErrorPaths
{
    [Fact]
    public void TryValidate_Renders_Deep_Member_Paths()
    {
        var target = new Level1 { Child = new() { Child = new() { Child = new() } } };

        Assert.False(MiniValidator.TryValidate(target, out var errors));

        Assert.Equal(new[] { "Child.Child.Child.Name", "Child.Child.Name", "Child.Name", "Name" }, errors.Keys.Order());
    }

    [Fact]
    public void TryValidate_Does_Not_Advance_Index_For_Null_Items()
    {
        var target = new ItemList { Items = new() { null, new Item(), null, new Item { Name = "ok" }, new Item() } };

        Assert.False(MiniValidator.TryValidate(target, out var errors));

        Assert.Equal(new[] { "Items[0].Name", "Items[2].Name" }, errors.Keys.Order());
    }

    [Fact]
    public void TryValidate_Renders_Root_Collection_And_Class_Level_Paths()
    {
        var target = new List<object> { new Item(), new SelfValidating(), new Level1 { Name = "ok", Child = new() { Child = new SelfValidatingLevel3() } } };

        Assert.False(MiniValidator.TryValidate(target, out var errors));

        Assert.Equal(new[] { "[0].Name", "[1]", "[1].Value", "[2].Child.Child", "[2].Child.Name" }, errors.Keys.Order());
    }

    [Fact]
    public void TryValidate_Renders_Root_Class_Level_Error_With_Empty_Key()
    {
        Assert.False(MiniValidator.TryValidate(new SelfValidating { Value = "ok" }, out var errors));

        Assert.Equal("Object error.", Assert.Single(Assert.Single(errors, e => e.Key == "").Value));
    }

    [Fact]
    public void TryValidate_Renders_Nested_Collection_Paths()
    {
        var target = new Matrix();

        Assert.False(MiniValidator.TryValidate(target, out var polymorphicErrors));
        Assert.False(MiniValidator.TryValidate(target, out var declaredErrors, new MiniValidationOptions { EnablePolymorphicTraversal = false }));

        Assert.Equal(new[] { "Rows.[0].[1].Name", "Rows.[1].[0].Name" }, polymorphicErrors.Keys.Order());
        Assert.Equal(new[] { "Rows[0][1].Name", "Rows[1][0].Name" }, declaredErrors.Keys.Order());
    }

    [Fact]
    public void TryValidate_Merges_Errors_For_Same_Key_In_Order()
    {
        Assert.False(MiniValidator.TryValidate(new Wrapper { Inner = new SelfValidating() }, out var errors));

        Assert.Equal(new[] { "Inner", "Inner.Value" }, errors.Keys.Order());
        Assert.Equal(new[] { new RequiredAttribute().FormatErrorMessage(nameof(SelfValidating.Value)), "Value error." }, errors["Inner.Value"]);
    }

    [Fact]
    public void TryValidate_Renders_Json_Names_In_Collection_Paths()
    {
        var options = new MiniValidationOptions { JsonSerializerOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase } };
        var target = new Level1 { Name = "ok", Child = new() { Name = "ok", Child = new() } };

        Assert.False(MiniValidator.TryValidate(new List<Level1> { target }, out var errors, options));

        Assert.Equal("[0].child.child.name", Assert.Single(errors).Key);
    }

    [Fact]
    public void TryValidate_Uses_Collection_Prefix_For_Collection_External_Validator()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IValidate<List<Item?>>, ItemListValidator>()
            .BuildServiceProvider();

        Assert.False(MiniValidator.TryValidate(new Wrapper { Inner = new SelfValidating { Value = "x" }, Nested = new() { Items = new() { new Item() } } }, services, out var errors));

        Assert.Equal(new[] { "Inner", "Inner.Value", "Nested.Items", "Nested.Items.Count", "Nested.Items[0].Name" }, errors.Keys.Order());
    }

    [Fact]
    public void TryValidate_Returns_Independent_Mutable_Results_For_Valid_Objects()
    {
        Assert.True(MiniValidator.TryValidate(new Item { Name = "ok" }, out var first));
        Assert.True(MiniValidator.TryValidate(new Item { Name = "ok" }, out var second));

        Assert.NotSame(first, second);
        first.Add("key", new[] { "value" });
        Assert.Empty(second);
    }

    [Fact]
    public async Task TryValidateAsync_Returns_Independent_Mutable_Results_For_Valid_Objects()
    {
        var (_, first) = await MiniValidator.TryValidateAsync(new Item { Name = "ok" });
        var (_, second) = await MiniValidator.TryValidateAsync(new Item { Name = "ok" });

        Assert.NotSame(first, second);
        first.Add("key", new[] { "value" });
        Assert.Empty(second);
    }

    [Fact]
    public void TryValidate_Shares_Member_Context_With_Object_Callback_Only_Without_Type_Attributes()
    {
        var plain = new ContextCapture();
        var typed = new TypedContextCapture();

        Assert.True(MiniValidator.TryValidate(new ContextPair { Plain = plain, Typed = typed }, out _));

        Assert.Same(plain.MemberContext, plain.CallbackContext);
        Assert.NotNull(typed.TypeContext);
        Assert.NotSame(typed.MemberContext, typed.TypeContext);
        Assert.Same(typed.TypeContext, typed.CallbackContext);
        Assert.NotSame(plain.CallbackContext, typed.CallbackContext);
        Assert.Null(plain.CallbackContext!.MemberName);
        Assert.Equal(nameof(ContextCapture), plain.CallbackContext.DisplayName);
        Assert.Same(plain, plain.CallbackContext.ObjectInstance);
    }

    [Fact]
    public async Task TryValidateAsync_Renders_Paths_After_Async_Suspension()
    {
        var target = new AsyncWrapper { Items = new() { new AsyncChild(), new AsyncChild() } };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(target);

        Assert.False(isValid);
        Assert.Equal(new[] { "Items[0]", "Items[0].Name", "Items[1]", "Items[1].Name" }, errors.Keys.Order());
    }

    [Fact]
    public async Task TryValidateAsync_Isolates_Paths_Between_Overlapping_Calls()
    {
        await Task.WhenAll(Enumerable.Range(1, 16).Select(async count =>
        {
            var target = new AsyncWrapper { Items = Enumerable.Range(0, count).Select(_ => new AsyncChild()).ToList() };

            var (isValid, errors) = await MiniValidator.TryValidateAsync(target);

            Assert.False(isValid);
            Assert.Equal(count * 2, errors.Count);
            Assert.Contains($"Items[{count - 1}].Name", errors.Keys);
            Assert.DoesNotContain($"Items[{count}].Name", errors.Keys);
        }));
    }

    [Fact]
    public void TryValidate_Reports_Cyclic_Graph_Errors_Once()
    {
        var parent = new Cyclic();
        parent.Next = new Cyclic { Next = parent };

        Assert.False(MiniValidator.TryValidate(parent, out var errors));

        Assert.Equal(new[] { "Name", "Next.Name" }, errors.Keys.Order());
    }

    private class Level1
    {
        [Required]
        public string? Name { get; set; }

        public Level2? Child { get; set; }
    }

    private class Level2
    {
        [Required]
        public string? Name { get; set; }

        public Level3? Child { get; set; }
    }

    private class Level3
    {
        [Required]
        public string? Name { get; set; }

        public Level4? Child { get; set; }
    }

    private class Level4
    {
        [Required]
        public string? Name { get; set; }
    }

    private sealed class SelfValidatingLevel3 : Level3, IValidatableObject
    {
        public SelfValidatingLevel3() => Name = "ok";

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            yield return new ValidationResult("Object error.");
        }
    }

    private class Item
    {
        [Required]
        public string? Name { get; set; }
    }

    private sealed class ItemList
    {
        public List<Item?> Items { get; set; } = new();
    }

    private sealed class ItemListValidator : IValidate<List<Item?>>
    {
        public IEnumerable<ValidationResult> Validate(List<Item?> target, ValidationContext validationContext)
        {
            yield return new ValidationResult("List error.");
            yield return new ValidationResult("Count error.", new[] { nameof(target.Count) });
        }
    }

    private sealed class Matrix
    {
        public List<List<Item>> Rows { get; } = new()
        {
            new() { new Item { Name = "ok" }, new Item() },
            new() { new Item() }
        };
    }

    private class SelfValidating : IValidatableObject
    {
        [Required]
        public string? Value { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            yield return new ValidationResult("Object error.");
            yield return new ValidationResult("Value error.", new[] { nameof(Value) });
        }
    }

    private sealed class Wrapper
    {
        public SelfValidating? Inner { get; set; }

        public ItemList? Nested { get; set; }
    }

    private sealed class ContextPair
    {
        public ContextCapture? Plain { get; set; }

        public TypedContextCapture? Typed { get; set; }
    }

    private class ContextCapture : IValidatableObject
    {
        [CaptureContext]
        public string Value { get; set; } = "ok";

        public ValidationContext? MemberContext { get; set; }

        public ValidationContext? TypeContext { get; set; }

        public ValidationContext? CallbackContext { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            CallbackContext = validationContext;
            return Array.Empty<ValidationResult>();
        }
    }

    [CaptureContext]
    private sealed class TypedContextCapture : ContextCapture
    {
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Class)]
    private sealed class CaptureContextAttribute : ValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            var capture = (ContextCapture)validationContext.ObjectInstance;
            if (validationContext.MemberName is null)
            {
                capture.TypeContext = validationContext;
            }
            else
            {
                capture.MemberContext = validationContext;
            }

            return ValidationResult.Success;
        }
    }

    private sealed class AsyncWrapper
    {
        public List<AsyncChild> Items { get; set; } = new();
    }

    private sealed class AsyncChild : IAsyncValidatableObject
    {
        [Required]
        public string? Name { get; set; }

        public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ValidationResult("Async error.");
        }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) => throw new NotSupportedException();
    }

    private sealed class Cyclic
    {
        [Required]
        public string? Name { get; set; }

        public Cyclic? Next { get; set; }
    }
}
