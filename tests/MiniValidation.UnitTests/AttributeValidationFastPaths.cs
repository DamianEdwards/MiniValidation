using System.Reflection;

namespace MiniValidation.UnitTests;

public class AttributeValidationFastPaths
{
    [Theory]
    [InlineData(null)]
    [InlineData("valid")]
    [InlineData("invalid")]
    public void Attribute_Order_And_Results_Match_DataAnnotations(string? value)
    {
        var expectedTarget = new AttributeOrderModel { Name = value };
        var expectedResults = new List<ValidationResult>();
        var context = new ValidationContext(expectedTarget) { MemberName = nameof(AttributeOrderModel.Name) };
        var attributes = typeof(AttributeOrderModel).GetProperty(nameof(AttributeOrderModel.Name))!.GetCustomAttributes<ValidationAttribute>();
        var expectedValid = Validator.TryValidateValue(value, context, expectedResults, attributes);
        var actualTarget = new AttributeOrderModel { Name = value };

        var actualValid = MiniValidator.TryValidate(actualTarget, recurse: false, out var errors);

        Assert.Equal(expectedValid, actualValid);
        Assert.Equal(expectedTarget.Calls, actualTarget.Calls);
        if (expectedValid)
        {
            Assert.Empty(errors);
        }
        else
        {
            Assert.Equal(nameof(AttributeOrderModel.Name), Assert.Single(errors).Key);
            Assert.Equal(expectedResults.Select(result => result.ErrorMessage), errors[nameof(AttributeOrderModel.Name)]);
        }
    }

    private sealed class AttributeOrderModel
    {
        [Record("first"), FirstRequired, SecondRequired, Record("last")]
        public string? Name { get; init; }
        public List<string> Calls { get; } = new();
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = true)]
    private sealed class RecordAttribute : ValidationAttribute
    {
        private readonly string _name;
        public RecordAttribute(string name) => _name = name;
        public override object TypeId => _name;
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            ((AttributeOrderModel)validationContext.ObjectInstance).Calls.Add(_name);
            return Equals(value, "invalid") ? new ValidationResult(_name) : ValidationResult.Success;
        }
    }

    private sealed class FirstRequiredAttribute : RequiredAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            ((AttributeOrderModel)validationContext.ObjectInstance).Calls.Add("required-first");
            return value is null ? new ValidationResult("required") : ValidationResult.Success;
        }
    }

    private sealed class SecondRequiredAttribute : RequiredAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            ((AttributeOrderModel)validationContext.ObjectInstance).Calls.Add("required-second");
            return Equals(value, "invalid") ? new ValidationResult("required-second") : ValidationResult.Success;
        }
    }
}
