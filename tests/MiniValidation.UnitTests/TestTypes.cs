using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace MiniValidation.UnitTests;

[AlwaysInvalidType]
sealed class TypeAttributeOnlyModel { }

[AttributeUsage(AttributeTargets.Class)]
sealed class AlwaysInvalidTypeAttribute : ValidationAttribute
{
    protected override ValidationResult IsValid(object? value, ValidationContext validationContext) => new("Invalid object.");
}

class TestType
{
    [Required]
    public string? RequiredName { get; set; } = "Default";

    [Required, Display(Name = "Required name")]
    public string? RequiredNameWithDisplay { get; set; } = "Default";

    [Range(10, 100)]
    public int TenOrMore { get; set; } = 10;

    [Required]
    public virtual TestChildType Child { get; set; } = new TestChildType();

    public virtual TestValidatableChildType ValidatableChild { get; set; } = new TestValidatableChildType();

    public virtual TestValidatableOnlyType ValidatableOnlyChild { get; set; } = new TestValidatableOnlyType();

    public virtual object? PocoChild { get; set; } = default;

    public IAnInterface? InterfaceProperty { get; set; }

    [SkipRecursion]
    public TestChildType SkippedChild { get; set; } = new TestChildType();

    public IList<TestChildType> Children { get; } = new List<TestChildType>();
}

class TestValidatableType : TestType, IValidatableObject
{
    public int TwentyOrMore { get; set; } = 20;

    public override TestChildType Child { get; set; } = new TestChildTypeDerivative();

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TwentyOrMore < 20)
        {
            yield return new ValidationResult($"The field {validationContext.DisplayName} must have a value greater than 20.", new[] { nameof(TwentyOrMore) });
        }
    }
}

class TestValidatableOnlyType : IValidatableObject
{
    public int TwentyOrMore { get; set; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TwentyOrMore < 20)
        {
            yield return new ValidationResult($"The field {validationContext.DisplayName} must have a value greater than 20.", new[] { nameof(TwentyOrMore) });
        }
    }
}

class TestClassLevelValidatableOnlyType : IValidatableObject
{
    public int TwentyOrMore { get; set; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TwentyOrMore < 20)
        {
            yield return new ValidationResult($"The field {validationContext.DisplayName} must have a value greater than 20.");
        }
    }
}

class TestClassLevelValidatableOnlyTypeWithServiceProvider : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (validationContext.GetService(typeof(TestService)) == null)
        {
            yield return new ValidationResult($"This validationContext did not support ServiceProvider.", new[] { nameof(IServiceProvider) });
        }
    }
}

class TestTypeWithClassLevelValidation : IValidatableObject
{
    [Required]
    public string? RequiredName { get; set; } = "Default";

    public bool IsValid { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!IsValid)
        {
            yield return new ValidationResult($"{validationContext.DisplayName} is invalid.");
        }
    }
}

class TestClassWithEnumerable<TEnumerable>
{
    public IEnumerable<TEnumerable>? Enumerable { get; set; }
}

class TestClassLevelAsyncValidatableOnlyType : IAsyncValidatableObject
{
    public int TwentyOrMore { get; set; } = 20;

    public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        if (TwentyOrMore < 20)
        {
            yield return new ValidationResult($"The field {validationContext.DisplayName} must have a value greater than 20.");
        }
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        throw new NotSupportedException("Synchronous validation should not be called when async validation is available.");
}

class TestClassLevelAsyncValidatableOnlyTypeWithServiceProvider : IAsyncValidatableObject
{
    public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();

        if (validationContext.GetService(typeof(TestService)) == null)
        {
            yield return new ValidationResult($"This validationContext did not support ServiceProvider.", new[] { nameof(IServiceProvider) });
        }
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        throw new NotSupportedException("Synchronous validation should not be called when async validation is available.");
}

class TestService
{

}

class TestChildType
{
    [Required]
    public virtual string? RequiredCategory { get; set; } = "Default";

    [MinLength(5)]
    public string? MinLengthFive { get; set; } = "Default";

    public TestChildType? Child { get; set; }

    [SkipRecursion]
    public virtual TestChildType? SkippedChild { get; set; }

    internal static void AddDescendents(TestChildType target, int maxDepth, int currentDepth = 1)
    {
        if (currentDepth <= maxDepth)
        {
            target.Child = new();
            if (currentDepth < maxDepth)
            {
                AddDescendents(target.Child, maxDepth, currentDepth + 1);
            }
            else
            {
                target.Child.RequiredCategory = null;
            }
        }
    }
}

class TestValidatableChildType : TestChildType, IValidatableObject
{
    public int TwentyOrMore { get; set; } = 20;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (TwentyOrMore < 20)
        {
            yield return new ValidationResult($"The field {validationContext.DisplayName} must have a value greater than 20.", new[] { nameof(TwentyOrMore) });
        }
    }
}

class TestTypeWithAsyncChild
{
    public TestAsyncValidatableChildType? NeedsAsync { get; set; }
}

class TestAsyncValidatableChildType : TestChildType, IAsyncValidatableObject
{
    public int TwentyOrMore { get; set; } = 20;

    public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var taskToAwait = validationContext.GetService<Task>();
        if (taskToAwait is not null)
        {
            await taskToAwait;
        }

        if (TwentyOrMore < 20)
        {
            yield return new($"The field {validationContext.DisplayName} must have a value greater than 20.", new[] { nameof(TwentyOrMore) });
        }
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        throw new NotSupportedException("Synchronous validation should not be called when async validation is available.");
}

class TestTypeWithCachedAsyncChild
{
    public TestAsyncValidatableChildType? Child { get; set; }
}

class TestTypeWithAsyncAndPlainChildren
{
    public TestAsyncValidatableChildType? Async { get; set; }

    public TestPlainSiblingType? Plain { get; set; }
}

class TestPlainSiblingType
{
    [Required]
    public string? Name { get; set; } = "Name";
}

class TestCustomMessageAttribute : ValidationAttribute
{
    public TestCustomMessageAttribute()
        : base("The field {0} is invalid.")
    {
    }

    public override bool IsValid(object? value) => value is not "invalid";
}

class TestTypeWithCustomMessageAttribute
{
    [TestCustomMessage]
    public string? Value { get; set; }
}

class TestCancellationObservingType : IAsyncValidatableObject
{
    public CancellationToken ObservedToken { get; private set; }

    public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObservedToken = cancellationToken;
        await Task.Yield();
        yield break;
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        throw new NotSupportedException("Synchronous validation should not be called when async validation is available.");
}

#if NET11_0_OR_GREATER
class TestAsyncAttribute : AsyncValidationAttribute
{
    public TestAsyncAttribute()
        : base("The field {0} is not an allowed value.")
    {
    }

    public static int InvocationCount;

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
        throw new NotSupportedException("Synchronous validation should not be called when async validation is available.");

    protected override async Task<ValidationResult?> IsValidAsync(object? value, ValidationContext validationContext, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref InvocationCount);
        await Task.Yield();

        return value is "disallowed"
            ? new ValidationResult(FormatErrorMessage(validationContext.DisplayName), new[] { validationContext.MemberName! })
            : ValidationResult.Success;
    }
}

class TestTypeWithAsyncAttribute
{
    [Required, TestAsync, Display(Name = "Display name")]
    public string? Name { get; set; } = "allowed";
}

class TestTypeWithAsyncAttributeChild : TestChildType
{
    [TestAsync]
    public string? AsyncChecked { get; set; } = "allowed";
}
#endif

class TestChildTypeDerivative : TestChildType
{
    public override string? RequiredCategory { get; set; } = "Derived Default";

    [MinLength(10)]
    public string? DerivedMinLengthTen { get; set; } = "1234567890";
}

class TestSkippedChildType
{
    [Required]
    [SkipRecursion]
    public TestChildType? RequiredSkippedChild { get; set; }
}

struct TestStruct
{
    public TestStruct()
    {

    }

    [Required]
    public string? RequiredName { get; set; } = "Default";

    [Range(10, 100)]
    public int TenOrMore { get; set; } = 10;
}

class TestTypeWithFields
{
    [Required]
    public string? RequiredField = "Default";

    [Required, Display(Name = "Required field")]
    public string? RequiredFieldWithDisplay = "Default";

    [Range(10, 100)]
    public int TenOrMoreField = 10;

    public TestChildType FieldChild = new();

    [SkipRecursion]
    public TestChildType SkippedFieldChild = new();

    public IList<TestChildType> FieldChildren = new List<TestChildType>();
}

readonly struct TestReadonlyStructWithFields
{
    public TestReadonlyStructWithFields(string? requiredField = "Default", int tenOrMoreField = 10)
    {
        RequiredField = requiredField;
        TenOrMoreField = tenOrMoreField;
    }

    [Required]
    public readonly string? RequiredField;

    [Range(10, 100)]
    public readonly int TenOrMoreField;
}

interface IAnInterface { }

#if NET6_0_OR_GREATER
abstract record BaseRecordType(string Type);

record TestRecordType([Required, Display(Name = "Required name")] string RequiredName = "Default", [Range(10, 100)] int TenOrMore = 10)
    : BaseRecordType(nameof(TestRecordType))
{
#pragma warning disable IDE0060 // Remove unused parameter
    public TestRecordType(string anotherParam, bool doTheThing) : this("Another name", 23)
#pragma warning restore IDE0060 // Remove unused parameter
    {
    }
};
#endif

class ClassWithUri
{
    [Required]
    public Uri? BaseAddress { get; set; }
}

class TestTypeForTypeDescriptor
{
    public string? PropertyToBeRequired { get; set; }

    [MaxLength(1)]
    public string? AnotherProperty { get; set; } = "Test";
}

class TestTypeWithNotImplementedProperty
{
    [Required]
    public string? PropertyToBeRequired { get; set; }

    public TestTypeForTypeDescriptor NotImplementedProperty => throw new Exception();
}

class TestTypeWithFuncProperty
{
    public Func<object?> SomeFunc { get; set; } = () => null;
}

class TestTypeWithJsonSerializerOptions
{
    public System.Text.Json.JsonSerializerOptions Options { get; set; } = new(System.Text.Json.JsonSerializerDefaults.Web);
}

class TestTypeWithObjectPayload
{
    public object? Payload { get; set; }
}
