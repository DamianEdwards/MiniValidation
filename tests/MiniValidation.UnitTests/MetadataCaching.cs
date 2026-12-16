using System.ComponentModel;

namespace MiniValidation.UnitTests;

public class MetadataCaching
{
    [Fact]
    public void RequiresValidation_Memoizes_Recursive_And_Shallow_Results_Independently()
    {
        Assert.False(MiniValidator.RequiresValidation(typeof(MetadataParent), recurse: false));
        Assert.True(MiniValidator.RequiresValidation(typeof(MetadataParent), recurse: true));
        Assert.False(MiniValidator.RequiresValidation(typeof(MetadataParent), recurse: false));

        var declaredOnly = new MiniValidationOptions { EnablePolymorphicTraversal = false };
        Assert.False(MiniValidator.RequiresValidation(typeof(MetadataParent), recurse: true, declaredOnly));
        Assert.True(MiniValidator.RequiresValidation(typeof(MetadataParent), recurse: true));
    }

    [Fact]
    public void RequiresValidation_Is_Recomputed_After_TypeDescriptor_Refresh()
    {
        var declaredOnly = new MiniValidationOptions { EnablePolymorphicTraversal = false };
        Assert.False(MiniValidator.RequiresValidation(typeof(RefreshedTarget), recurse: false));
        Assert.False(MiniValidator.RequiresValidation(typeof(RefreshedParent), recurse: true, declaredOnly));
        Assert.True(MiniValidator.TryValidate(new RefreshedTarget(), out _));

        TypeDescriptor.AddAttributes(typeof(RefreshedTarget), new AlwaysInvalidAttribute());

        Assert.True(MiniValidator.RequiresValidation(typeof(RefreshedTarget), recurse: false));
        Assert.True(MiniValidator.RequiresValidation(typeof(RefreshedParent), recurse: true, declaredOnly));
        Assert.False(MiniValidator.TryValidate(new RefreshedTarget(), out var errors));
        Assert.Single(errors);
        Assert.False(MiniValidator.TryValidate(new RefreshedParent { Child = new() }, out errors, declaredOnly));
        Assert.Single(errors);
    }

    [Fact]
    public void RequiresValidation_Honors_Recursion_Flags_For_Root_Interfaces_And_Enumerables()
    {
        Assert.True(MiniValidator.RequiresValidation(typeof(MetadataValidatableObject), recurse: false));
        Assert.False(MiniValidator.RequiresValidation(typeof(List<int>), recurse: false));
        Assert.True(MiniValidator.RequiresValidation(typeof(List<int>), recurse: true));
    }

    [Theory]
    [InlineData(typeof(MetadataValidatableObject), false)]
    [InlineData(typeof(MetadataValidatableObject), true)]
    [InlineData(typeof(MetadataAsyncRoot), false)]
    [InlineData(typeof(MetadataAsyncRoot), true)]
    [InlineData(typeof(MetadataEnumerable), true)]
    public void RequiresValidation_Does_Not_Inspect_Metadata_For_Root_Short_Circuits(Type type, bool recurse)
    {
        var provider = new ThrowingTypeDescriptionProvider();
        TypeDescriptor.AddProvider(provider, type);
        try
        {
            Assert.True(MiniValidator.RequiresValidation(type, recurse));
            Assert.True(MiniValidator.RequiresValidation(type, recurse, new MiniValidationOptions { EnablePolymorphicTraversal = false }));
        }
        finally
        {
            TypeDescriptor.RemoveProvider(provider, type);
        }
    }

    [Fact]
    public void RequiresValidation_Still_Inspects_Metadata_For_Shallow_Enumerable_Roots()
    {
        var type = typeof(MetadataEnumerable);
        var provider = new ThrowingTypeDescriptionProvider();
        TypeDescriptor.AddProvider(provider, type);
        try
        {
            Assert.Throws<InvalidOperationException>(() => MiniValidator.RequiresValidation(type, recurse: false));
        }
        finally
        {
            TypeDescriptor.RemoveProvider(provider, type);
        }
    }

    [Fact]
    public void Root_Metadata_Respects_Child_Suppression_And_SkipRecursion()
    {
        var suppressing = new MiniValidationOptions
        {
            EnablePolymorphicTraversal = false,
            SuppressChildValidationTypes = new[] { typeof(MetadataRequiredChild) },
        };

        Assert.True(MiniValidator.RequiresValidation(typeof(MetadataDeclaredParent), recurse: true, new MiniValidationOptions { EnablePolymorphicTraversal = false }));
        Assert.False(MiniValidator.RequiresValidation(typeof(MetadataDeclaredParent), recurse: true, suppressing));
        Assert.True(MiniValidator.TryValidate(new MetadataDeclaredParent { Child = new() }, out _, suppressing));
        Assert.False(MiniValidator.RequiresValidation(typeof(MetadataSkippedParent), recurse: true, new MiniValidationOptions { EnablePolymorphicTraversal = false }));
    }

    [Fact]
    public void Synchronous_Entry_Still_Fails_Fast_For_Async_Validatable_Roots()
    {
        Assert.Throws<ArgumentException>("target", () => MiniValidator.TryValidate(new MetadataAsyncRoot(), out _));
    }

    public class MetadataParent
    {
        public MetadataUnvalidatedChild? Child { get; set; } = new();
    }

    public class MetadataUnvalidatedChild
    {
        public string? Name { get; set; }
    }

    public class RefreshedTarget
    {
        public string? Name { get; set; }
    }

    public class RefreshedParent
    {
        public RefreshedTarget? Child { get; set; }
    }

    public class MetadataRequiredChild
    {
        [Required]
        public string? Name { get; set; }
    }

    public class MetadataDeclaredParent
    {
        public MetadataRequiredChild? Child { get; set; }
    }

    public class MetadataSkippedParent
    {
        [SkipRecursion]
        public MetadataRequiredChild? Child { get; set; }
    }

    public class MetadataValidatableObject : IValidatableObject
    {
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) => Array.Empty<ValidationResult>();
    }

    public class MetadataEnumerable : List<int>
    {
    }

    public class MetadataAsyncRoot : IAsyncValidatableObject
    {
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) => Array.Empty<ValidationResult>();

        public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield break;
        }
    }

    [AttributeUsage(AttributeTargets.Class)]
    private sealed class AlwaysInvalidAttribute : ValidationAttribute
    {
        public override bool IsValid(object? value) => false;
    }

    private sealed class ThrowingTypeDescriptionProvider : TypeDescriptionProvider
    {
        public override ICustomTypeDescriptor GetTypeDescriptor(Type objectType, object? instance) =>
            throw new InvalidOperationException("Root metadata must not be inspected.");
    }
}
