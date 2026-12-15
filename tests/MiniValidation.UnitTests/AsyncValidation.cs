#if NET11_0_OR_GREATER
using Microsoft.Extensions.DependencyInjection;
#endif

namespace MiniValidation.UnitTests;

public class AsyncValidation
{
    [Fact]
    public void TryValidate_Throws_For_AsyncValidatableObject_Without_AllowAsync_Even_When_It_Would_Complete_Synchronously()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestAsyncValidatableChildType { TwentyOrMore = 12 }
        };

        Assert.Throws<InvalidOperationException>(() => MiniValidator.TryValidate(thingToValidate, out _));
    }

    [Fact]
    public async Task TryValidate_Throws_For_Type_With_AsyncValidatableObject_Child_Already_In_Cache()
    {
        // Validate the child type first so it is cached before its parent type is visited
        await MiniValidator.TryValidateAsync(new TestAsyncValidatableChildType());

        Assert.Throws<ArgumentException>("target", () => MiniValidator.TryValidate(new TestTypeWithCachedAsyncChild(), out _));
    }

    [Fact]
    public void TryValidate_Does_Not_Require_Async_For_Sibling_Of_AsyncValidatableObject_Property()
    {
        Assert.Throws<ArgumentException>("target", () => MiniValidator.TryValidate(new TestTypeWithAsyncAndPlainChildren(), out _));

        var isValid = MiniValidator.TryValidate(new TestPlainSiblingType(), out var errors);

        Assert.True(isValid);
        Assert.Empty(errors);
    }

    [Fact]
    public void Custom_ValidationAttribute_With_ErrorMessage_Constructor_Is_Only_Applied_Once()
    {
        var isValid = MiniValidator.TryValidate(new TestTypeWithCustomMessageAttribute { Value = "invalid" }, out var errors);

        Assert.False(isValid);
        Assert.Single(Assert.Single(errors).Value);
    }

    [Fact]
    public async Task TryValidateAsync_Throws_When_CancellationToken_Is_Canceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await MiniValidator.TryValidateAsync(new TestClassLevelAsyncValidatableOnlyType(), cts.Token));
    }

    [Fact]
    public async Task TryValidateAsync_Passes_CancellationToken_To_AsyncValidatableObject()
    {
        using var cts = new CancellationTokenSource();
        var thingToValidate = new TestCancellationObservingType();

        await MiniValidator.TryValidateAsync(thingToValidate, cts.Token);

        Assert.Equal(cts.Token, thingToValidate.ObservedToken);
    }

#if NET11_0_OR_GREATER
    [Fact]
    public async Task AsyncValidationAttribute_On_Field_Requires_Async_And_Reports_Field_Error()
    {
        var thingToValidate = new TestTypeWithAsyncField();

        Assert.Throws<ArgumentException>("target", () => MiniValidator.TryValidate(thingToValidate, out _));
        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);

        Assert.False(isValid);
        Assert.Equal(nameof(TestTypeWithAsyncField.Name), Assert.Single(errors).Key);
    }

    private class TestTypeWithAsyncField
    {
        [TestAsync]
        public string Name = "disallowed";
    }

    [Fact]
    public async Task TryValidateAsync_Aggregates_Async_Field_And_Registered_Validator_Errors()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IAsyncValidate<TestTypeWithAsyncField>, ExternalAsyncFieldValidator>()
            .BuildServiceProvider();
        var target = new TestTypeWithAsyncField();

        Assert.Throws<ArgumentException>("target", () => MiniValidator.TryValidate(target, serviceProvider, out _));
        var (isValid, errors) = await MiniValidator.TryValidateAsync(target, serviceProvider);

        Assert.False(isValid);
        var error = Assert.Single(errors);
        Assert.Equal(nameof(target.Name), error.Key);
        Assert.Equal(2, error.Value.Length);
        Assert.Contains("Name was rejected by the registered validator.", error.Value);
    }

    private sealed class ExternalAsyncFieldValidator : IAsyncValidate<TestTypeWithAsyncField>
    {
        public async Task<IEnumerable<ValidationResult>> ValidateAsync(TestTypeWithAsyncField target, ValidationContext validationContext)
        {
            await Task.Yield();
            return new[] { new ValidationResult("Name was rejected by the registered validator.", new[] { nameof(target.Name) }) };
        }
    }

    [Fact]
    public async Task TryValidateAsync_Invalid_When_AsyncValidationAttribute_Is_Invalid()
    {
        var thingToValidate = new TestTypeWithAsyncAttribute { Name = "disallowed" };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);

        Assert.False(isValid);
        var error = Assert.Single(errors);
        Assert.Equal(nameof(TestTypeWithAsyncAttribute.Name), error.Key);
        Assert.Equal("The field Display name is not an allowed value.", Assert.Single(error.Value));
    }

    [Fact]
    public async Task TryValidateAsync_Skips_AsyncValidationAttribute_When_Required_Fails()
    {
        var thingToValidate = new TestTypeWithAsyncAttribute { Name = null };
        var invocationCount = TestAsyncAttribute.InvocationCount;

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);

        Assert.False(isValid);
        Assert.Single(Assert.Single(errors).Value);
        Assert.Equal(invocationCount, TestAsyncAttribute.InvocationCount);
    }

    [Fact]
    public void TryValidate_Throws_For_AsyncValidationAttribute_Without_AllowAsync()
    {
        var thingToValidate = new TestTypeWithAsyncAttribute { Name = "disallowed" };

        Assert.Throws<ArgumentException>("target", () => MiniValidator.TryValidate(thingToValidate, out _));
    }

    [Fact]
    public void TryValidate_Validates_AsyncValidationAttribute_With_AllowAsync()
    {
        var thingToValidate = new TestTypeWithAsyncAttribute { Name = "disallowed" };

        var isValid = MiniValidator.TryValidate(thingToValidate, recurse: true, allowAsync: true, out var errors);

        Assert.False(isValid);
        Assert.Equal(nameof(TestTypeWithAsyncAttribute.Name), Assert.Single(errors).Key);
    }

    [Fact]
    public void TryValidate_Throws_For_Polymorphic_Child_With_AsyncValidationAttribute_Without_AllowAsync()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestTypeWithAsyncAttributeChild { AsyncChecked = "disallowed" }
        };
        var invocationCount = TestAsyncAttribute.InvocationCount;

        Assert.Throws<InvalidOperationException>(() => MiniValidator.TryValidate(thingToValidate, out _));
        Assert.Equal(invocationCount, TestAsyncAttribute.InvocationCount);
    }

    [Fact]
    public async Task TryValidateAsync_Invalid_When_Polymorphic_Child_AsyncValidationAttribute_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestTypeWithAsyncAttributeChild { AsyncChecked = "disallowed" }
        };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);

        Assert.False(isValid);
        Assert.Equal($"{nameof(TestValidatableType.PocoChild)}.{nameof(TestTypeWithAsyncAttributeChild.AsyncChecked)}", Assert.Single(errors).Key);
    }
#endif
}
