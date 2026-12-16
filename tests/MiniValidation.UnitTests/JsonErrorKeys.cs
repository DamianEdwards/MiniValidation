using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace MiniValidation.UnitTests;

public class JsonErrorKeys
{
    [Fact]
    public void TryValidate_Uses_Json_Names_In_Nested_Paths_Without_Changing_Messages()
    {
        var target = new Order();
        var serializerOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var camelCase = new MiniValidationOptions { JsonSerializerOptions = serializerOptions };
        serializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        var snakeCase = new MiniValidationOptions { JsonSerializerOptions = serializerOptions };
        var attributesOnly = new MiniValidationOptions { JsonSerializerOptions = new() };

        Assert.False(MiniValidator.TryValidate(target, out var camelErrors, camelCase));
        Assert.False(MiniValidator.TryValidate(target, out var snakeErrors, snakeCase));
        Assert.False(MiniValidator.TryValidate(target, out var attributeErrors, attributesOnly));
        Assert.False(MiniValidator.TryValidate(target, out var defaultErrors));

        var defaultMessage = Assert.Single(Assert.Single(defaultErrors).Value);
        Assert.Contains("ProductCode", defaultMessage);
        Assert.Equal(defaultMessage, Assert.Single(defaultErrors["LineItems[0].ProductCode"]));
        Assert.Equal(defaultMessage, Assert.Single(camelErrors["items[0].productCode"]));
        Assert.Equal(defaultMessage, Assert.Single(snakeErrors["items[0].product_code"]));
        Assert.Equal(defaultMessage, Assert.Single(attributeErrors["items[0].ProductCode"]));
        Assert.Single(camelErrors);
        Assert.Single(snakeErrors);
        Assert.Single(attributeErrors);
    }

    [Fact]
    public async Task TryValidateAsync_Maps_Known_Validator_Members_And_Preserves_Other_Keys()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IAsyncValidate<CallbackModel>, CallbackModelValidator>()
            .BuildServiceProvider();
        var target = new { NestedModel = new CallbackModel() };
        var options = new MiniValidationOptions
        {
            JsonSerializerOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }
        };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(target, services, recurse: true, default, options);

        Assert.False(isValid);
        Assert.Equal(3, errors.Count);
        Assert.Equal(new[] { "Self validation.", "External validation." }, errors["nestedModel.identifier"]);
        Assert.Equal("Object error.", Assert.Single(errors["nestedModel"]));
        Assert.Equal("Custom error.", Assert.Single(errors["nestedModel.Custom.Path"]));
    }

    private sealed class Order
    {
        [JsonPropertyName("items")]
        public LineItem[] LineItems { get; } = new[] { new LineItem() };
    }

    private sealed class LineItem
    {
        [Required]
        public string? ProductCode { get; set; }
    }

    private sealed class CallbackModel : IValidatableObject
    {
        [JsonPropertyName("identifier")]
        public string ItemCode { get; } = "abc";

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            yield return new ValidationResult("Self validation.", new[] { nameof(ItemCode) });
            yield return new ValidationResult("Object error.");
            yield return new ValidationResult("Custom error.", new[] { "Custom.Path" });
        }
    }

    private sealed class CallbackModelValidator : IAsyncValidate<CallbackModel>
    {
        public Task<IEnumerable<ValidationResult>> ValidateAsync(CallbackModel target, ValidationContext validationContext) =>
            Task.FromResult<IEnumerable<ValidationResult>>(new[]
            {
                new ValidationResult("External validation.", new[] { nameof(CallbackModel.ItemCode) })
            });
    }
}
