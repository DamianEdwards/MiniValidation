using System.Collections;
using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace MiniValidation.UnitTests;

public class Recursion
{
    [Fact]
    public void Disabling_Polymorphic_Traversal_Skips_Getters_In_Both_Cache_Initializer_Orders()
    {
        var model = new ModelWithPolymorphicGetter();
        var disabled = new MiniValidationOptions { EnablePolymorphicTraversal = false, JsonSerializerOptions = new(JsonSerializerDefaults.Web) };
        var enabled = new MiniValidationOptions { JsonSerializerOptions = new(JsonSerializerDefaults.Web) };
        var disabledAgain = new MiniValidationOptions { JsonSerializerOptions = new(JsonSerializerDefaults.Web), EnablePolymorphicTraversal = false };

        Assert.False(MiniValidator.RequiresValidation(model.GetType(), recurse: true, disabled));
        Assert.True(MiniValidator.TryValidate(model, out _, disabled));
        Assert.False(MiniValidator.TryValidate(model, out var errors, enabled));
        Assert.Equal("onlyAtRuntime.derivedValue", Assert.Single(errors).Key);
        Assert.True(MiniValidator.TryValidate(model, out _, disabledAgain));
        Assert.Equal(1, model.GetterCalls);
    }

    [Fact]
    public async Task Disabling_Polymorphic_Traversal_Preserves_Member_Rules_And_Runtime_Rules_On_Reached_Objects()
    {
        var options = new MiniValidationOptions { EnablePolymorphicTraversal = false };
        var model = new ModelWithDeclaredBranches();

        var (valid, errors) = await MiniValidator.TryValidateAsync(model, null, recurse: true, default, options);

        Assert.False(valid);
        Assert.Equal(new[] { "Items[0][0].DerivedValue", "Missing", "Skipped.Value" }, errors.Keys.Order());
        Assert.Equal(1, model.CheckedGetterCalls);
        Assert.Equal(0, model.Skipped.EnumerationCount);
        Assert.False(MiniValidator.TryValidate((object)new RuntimeRules(), out errors, options));
        Assert.Equal("DerivedValue", Assert.Single(errors).Key);
    }

    [Fact]
    public void Disabling_Polymorphic_Traversal_Keeps_Declared_Collection_Validators_Only()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IValidate<ExternalOnly>, ExternalOnlyValidator>()
            .BuildServiceProvider();
        var model = new
        {
            Declared = new[] { new ExternalOnly() },
            Runtime = new object[] { new ExternalOnly() }
        };

        Assert.False(MiniValidator.TryValidate(model, out var errors, new MiniValidationOptions { EnablePolymorphicTraversal = false }, services));
        Assert.Equal("Declared[0].Value", Assert.Single(errors).Key);
        Assert.False(MiniValidator.TryValidate(model, services, out errors));
        Assert.Contains("Runtime[0].Value", errors.Keys);
    }

    private sealed class ModelWithPolymorphicGetter
    {
        public int GetterCalls;

        public object OnlyAtRuntime
        {
            get
            {
                GetterCalls++;
                return new RuntimeRules();
            }
        }
    }

    private sealed class ModelWithDeclaredBranches
    {
        public int CheckedGetterCalls;

        [Required]
        public object Checked
        {
            get
            {
                CheckedGetterCalls++;
                return new RuntimeRules();
            }
        }

        [Required]
        public object? Missing { get; }

        public DeclaredRules[][] Items { get; } = new[] { new DeclaredRules[] { new RuntimeRules() } };

        public CollectionWithOwnValidation Skipped { get; } = new();

        public CycleStart Cycle => throw new InvalidOperationException();
    }

    private sealed class CycleStart
    {
        public CycleEnd? End { get; }
    }

    private sealed class CycleEnd
    {
        public CycleStart? Start { get; }
    }

    private class DeclaredRules
    {
        [Required]
        public string Value { get; } = "valid";
    }

    private sealed class RuntimeRules : DeclaredRules
    {
        [Required]
        public string? DerivedValue { get; }
    }

    private sealed class CollectionWithOwnValidation : IEnumerable<object>
    {
        [Required]
        public string? Value { get; }

        public int EnumerationCount;

        public IEnumerator<object> GetEnumerator()
        {
            EnumerationCount++;
            yield return new RuntimeRules();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ExternalOnly { }

    private sealed class ExternalOnlyValidator : IValidate<ExternalOnly>
    {
        public IEnumerable<ValidationResult> Validate(ExternalOnly target, ValidationContext validationContext) =>
            new[] { new ValidationResult("Invalid value.", new[] { "Value" }) };
    }

    [Fact]
    public void Declared_Suppression_Skips_Getter_But_Preserves_Member_Validation()
    {
        Type[] types = { typeof(TestChildType) };
        var options = new MiniValidationOptions { SuppressChildValidationTypes = types };
        types[0] = typeof(string);
        var model = new ModelWithSuppressedGetter();

        Assert.False(MiniValidator.TryValidate(model, out var errors, options));
        Assert.Equal(nameof(ModelWithSuppressedGetter.RequiredChild), Assert.Single(errors).Key);
        Assert.Throws<InvalidOperationException>(() => MiniValidator.TryValidate(model, out _));
    }

    [Fact]
    public void Suppression_Is_Isolated_By_Policy_And_Does_Not_Apply_To_The_Root()
    {
        var model = new ModelWithChild();
        var options = new MiniValidationOptions { SuppressChildValidationTypes = new[] { typeof(TestChildType) } };

        Assert.True(MiniValidator.RequiresValidation(typeof(ModelWithChild)));
        Assert.False(MiniValidator.RequiresValidation(typeof(ModelWithChild), recurse: true, options));
        Assert.True(MiniValidator.TryValidate(model, out var errors, options));
        Assert.Empty(errors);

        Assert.False(MiniValidator.TryValidate(model, out errors));
        Assert.Equal("Child.RequiredCategory", Assert.Single(errors).Key);
        Assert.False(MiniValidator.TryValidate(model.Child, out errors, options));
        Assert.Equal("RequiredCategory", Assert.Single(errors).Key);
    }

    [Fact]
    public void Runtime_Suppression_Skips_Collection_Items_Without_Shifting_Error_Indexes()
    {
        var options = new MiniValidationOptions { SuppressChildValidationTypes = new[] { typeof(ISuppressedChild) } };
        TestChildType[] children = { new SuppressedChild(), new() { RequiredCategory = null } };

        Assert.False(MiniValidator.TryValidate(children, out var errors, options));
        Assert.Equal("[1].RequiredCategory", Assert.Single(errors).Key);
    }

    [Fact]
    public void Framework_Child_Suppression_Skips_Declared_And_Runtime_Matches()
    {
        Assert.True(MiniValidator.TryValidate(new ModelWithFrameworkChildren(), out var errors));
        Assert.Empty(errors);
    }

    [Fact]
    public void TypeDescriptor_Refresh_Invalidates_Options_Metadata_Including_Parents()
    {
        var options = new MiniValidationOptions { SuppressChildValidationTypes = new[] { typeof(Uri) } };
        var declaredOptions = new MiniValidationOptions
        {
            EnablePolymorphicTraversal = false,
            SuppressChildValidationTypes = new[] { typeof(Uri) }
        };
        var model = new ModelWithRuntimeMetadata();

        Assert.True(MiniValidator.TryValidate(model, out _, options));
        Assert.False(MiniValidator.RequiresValidation(model.GetType(), recurse: true, declaredOptions));
        typeof(ChildWithRuntimeMetadata).AttachAttribute(nameof(ChildWithRuntimeMetadata.Value), _ => new RequiredAttribute());

        Assert.False(MiniValidator.TryValidate(model, out var errors, options));
        Assert.Equal("Child.Value", Assert.Single(errors).Key);
        Assert.False(MiniValidator.TryValidate(model, out errors, declaredOptions));
        Assert.Equal("Child.Value", Assert.Single(errors).Key);
    }

    private sealed class ModelWithSuppressedGetter
    {
        public TestChildType Child => throw new InvalidOperationException();

        [Required]
        public TestChildType? RequiredChild => null;
    }

    private sealed class ModelWithChild
    {
        public TestChildType Child { get; } = new() { RequiredCategory = null };
    }

    private sealed class ModelWithRuntimeMetadata
    {
        public ChildWithRuntimeMetadata Child { get; } = new();
    }

    private sealed class ChildWithRuntimeMetadata
    {
        public string? Value { get; set; }
    }

    private interface ISuppressedChild { }

    private sealed class SuppressedChild : TestChildType, ISuppressedChild
    {
        [Required]
        public string? AnotherRequiredProperty => null;
    }

    private sealed class ModelWithFrameworkChildren
    {
        public Uri Address => throw new InvalidOperationException();
        public Stream Stream => throw new InvalidOperationException();
        public CancellationToken Token => throw new InvalidOperationException();
        public object FormFile { get; } = new FakeFormFile();
    }

    private sealed class FakeFormFile : Microsoft.AspNetCore.Http.IFormFile
    {
        [Required]
        public string? Name => throw new InvalidOperationException();
    }

    [Fact]
    public void Refreshing_A_Child_Type_Updates_The_Cached_Parent()
    {
        var target = new RefreshableParent();
        Assert.True(MiniValidator.TryValidate(target, out _));

        var provider = TypeDescriptor.AddAttributes(typeof(RefreshableChild), new AlwaysInvalidTypeAttribute());
        try
        {
            Assert.False(MiniValidator.TryValidate(target, out var errors));
            Assert.Equal(nameof(RefreshableParent.Child), Assert.Single(errors).Key);
        }
        finally
        {
            TypeDescriptor.RemoveProvider(provider, typeof(RefreshableChild));
            TypeDescriptor.Refresh(typeof(RefreshableChild));
        }

        Assert.True(MiniValidator.TryValidate(target, out _));
    }

    private sealed class RefreshableParent
    {
        public RefreshableChild Child { get; } = new();
    }

    private sealed class RefreshableChild { }

    [Fact]
    public void Type_Attribute_Errors_Are_Reported_For_Polymorphic_Collection_Items()
    {
        var target = new PolymorphicCollections
        {
            Array = new object[] { new TypeAttributeOnlyModel() },
            DecoratedItems = new() { new TypeAttributeOnlyModel() }
        };

        Assert.False(MiniValidator.TryValidate(target, out var errors));
        Assert.Equal(3, errors.Count);
        Assert.Contains("Array[0]", errors.Keys);
        Assert.Contains("DecoratedItems", errors.Keys);
        Assert.Contains("DecoratedItems[0]", errors.Keys);
    }

    private sealed class PolymorphicCollections
    {
        public object[]? Array { get; init; }
        public DecoratedPolymorphicCollection? DecoratedItems { get; init; }
    }

    [AlwaysInvalidType]
    private sealed class DecoratedPolymorphicCollection : List<object> { }

    [Fact]
    public void Type_Attribute_Errors_Are_Reported_On_Children_And_Collection_Items()
    {
        var target = new TypeAttributeGraph
        {
            Child = new(),
            PolymorphicChild = new TypeAttributeOnlyModel(),
            Items = new[] { new TypeAttributeOnlyModel() },
            DecoratedItems = new() { new() },
            Skipped = new()
        };

        Assert.False(MiniValidator.TryValidate(target, out var errors));
        Assert.Equal(5, errors.Count);
        Assert.Contains("Child", errors.Keys);
        Assert.Contains("PolymorphicChild", errors.Keys);
        Assert.Contains("Items[0]", errors.Keys);
        Assert.Contains("DecoratedItems", errors.Keys);
        Assert.Contains("DecoratedItems[0]", errors.Keys);
        Assert.True(MiniValidator.TryValidate(target, recurse: false, out errors));
        Assert.Empty(errors);
    }

    [Fact]
    public void Type_Attributes_Still_Run_On_Same_Type_Children_Of_Invalid_Objects()
    {
        var target = new TypeAttributeNode { Child = new() };

        Assert.False(MiniValidator.TryValidate(target, out var errors));
        Assert.Equal(2, errors.Count);
        Assert.Contains("", errors.Keys);
        Assert.Contains("Child", errors.Keys);
    }

    private sealed class TypeAttributeGraph
    {
        public TypeAttributeOnlyModel? Child { get; init; }
        public object? PolymorphicChild { get; init; }
        public TypeAttributeOnlyModel[]? Items { get; init; }
        public DecoratedCollection? DecoratedItems { get; init; }
        [SkipRecursion]
        public TypeAttributeOnlyModel? Skipped { get; init; }
    }

    [AlwaysInvalidType]
    private sealed class DecoratedCollection : List<TypeAttributeOnlyModel> { }

    [AlwaysInvalidType]
    private sealed class TypeAttributeNode
    {
        public TypeAttributeNode? Child { get; init; }
    }

    [Fact]
    public void Recurses_When_Top_Level_Is_Invalid()
    {
        var thingToValidate = new TestType { RequiredName = null, Child = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(3, errors.Count);
        Assert.Collection(errors,
            entry => Assert.Equal($"{nameof(TestType.RequiredName)}", entry.Key),
            entry => Assert.Equal($"{nameof(TestType.Child)}.{nameof(TestChildType.RequiredCategory)}", entry.Key),
            entry => Assert.Equal($"{nameof(TestType.Child)}.{nameof(TestChildType.MinLengthFive)}", entry.Key)
        );
    }

    [Fact]
    public void Invalid_When_Child_Invalid_And_Recurse_True()
    {
        var thingToValidate = new TestType { Child = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Invalid_When_Child_Invalid_And_Recurse_Default()
    {
        var thingToValidate = new TestType { Child = new TestChildType { RequiredCategory = null } };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    [Fact]
    public void Valid_When_Child_Invalid_And_Recurse_False()
    {
        var thingToValidate = new TestType { Child = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: false, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Valid_When_Child_Invalid_And_Property_Decorated_With_SkipRecursion()
    {
        var thingToValidate = new TestType { SkippedChild = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: false, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Invalid_When_Field_Child_Invalid_And_Recurse_Default()
    {
        var thingToValidate = new TestTypeWithFields { FieldChild = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Collection(errors,
            entry => Assert.Equal($"{nameof(TestTypeWithFields.FieldChild)}.{nameof(TestChildType.RequiredCategory)}", entry.Key),
            entry => Assert.Equal($"{nameof(TestTypeWithFields.FieldChild)}.{nameof(TestChildType.MinLengthFive)}", entry.Key)
        );
    }

    [Fact]
    public void Valid_When_Field_Child_Invalid_And_Recurse_False()
    {
        var thingToValidate = new TestTypeWithFields { FieldChild = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: false, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Valid_When_Field_Child_Invalid_And_Field_Decorated_With_SkipRecursion()
    {
        var thingToValidate = new TestTypeWithFields { SkippedFieldChild = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Required_Skipped_Field_Is_Validated_Without_Validating_Its_Child(bool hasChild)
    {
        var thingToValidate = new TestTypeWithRequiredSkippedField
        {
            Child = hasChild ? new TestValidatableOnlyType { TwentyOrMore = 12 } : null
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.Equal(hasChild, result);
        if (hasChild)
        {
            Assert.Empty(errors);
        }
        else
        {
            Assert.Equal(nameof(TestTypeWithRequiredSkippedField.Child), Assert.Single(errors).Key);
        }
    }

    private class TestTypeWithRequiredSkippedField
    {
        [Required, SkipRecursion]
        public TestValidatableOnlyType? Child;
    }

    [Fact]
    public void Invalid_When_Enumerable_Item_Invalid_When_Recurse_Default()
    {
        var thingToValidate = new List<TestType> { new() { Child = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } } };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Invalid_When_Enumerable_Item_Invalid_When_Recurse_True()
    {
        var thingToValidate = new List<TestType> { new() { Child = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Valid_When_Enumerable_Item_Invalid_When_Recurse_False()
    {
        var thingToValidate = new List<TestType> { new() { Child = new TestChildType { RequiredCategory = null, MinLengthFive = "123" } } };
        
        var result = MiniValidator.TryValidate(thingToValidate, recurse: false, out _);

        Assert.True(result);
    }

    [Fact]
    public void Valid_When_Enumerable_Item_Has_Invalid_Descendant_But_Property_Decorated_With_SkipRecursion()
    {
        var thingToValidate = new List<TestType> { new() { SkippedChild = new() { RequiredCategory = null } } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out _);

        Assert.True(result);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(11)]
    public void Error_Message_Keys_For_Descendants_Are_Formatted_Correctly(int maxDepth)
    {
        var thingToValidate = new TestType { Child = new() };

        TestChildType.AddDescendents(thingToValidate.Child, maxDepth);

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Single(errors);

        var messagePrefix = string.Concat(Enumerable.Repeat($"{nameof(TestType.Child)}.", maxDepth + 1));
        var entry = Assert.Single(errors);
        Assert.Equal($"{messagePrefix}{nameof(TestChildType.RequiredCategory)}", entry.Key);
    }

    [Fact]
    public void Error_Message_Keys_For_Root_Enumerable_Are_Formatted_Correctly()
    {
        var thingToValidate = new List<TestType>
        {
            new() ,
            new() { RequiredName = null, TenOrMore = 5 },
        };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Collection(errors,
            entry => Assert.Equal($"[1].{nameof(TestType.RequiredName)}", entry.Key),
            entry => Assert.Equal($"[1].{nameof(TestType.TenOrMore)}", entry.Key));
    }

    [Fact]
    public void Error_Message_Keys_For_Descendant_Enumerable_Are_Formatted_Correctly()
    {
        var thingToValidate = new TestType();
        thingToValidate.Children.Add(new() { });
        thingToValidate.Children.Add(new() { RequiredCategory = null });

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        var entry = Assert.Single(errors);
        Assert.Equal($"{nameof(TestType.Children)}[1].{nameof(TestChildType.RequiredCategory)}", entry.Key);
    }

    [Fact]
    public void All_Errors_In_Root_Enumerable_Are_Reported()
    {
        var thingToValidate = new List<TestType>
        {
            new() { RequiredName = null },
            new() { RequiredName = null },
        };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Contains($"[0].{nameof(TestType.RequiredName)}", errors.Keys);
        Assert.Contains($"[1].{nameof(TestType.RequiredName)}", errors.Keys);
    }

    [Fact]
    public void All_Errors_In_Descendant_Enumerable_Are_Reported()
    {
        var thingToValidate = new TestType();
        thingToValidate.Children.Add(new() { MinLengthFive = "123" });
        thingToValidate.Children.Add(new() { RequiredCategory = null });

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Contains($"{nameof(TestType.Children)}[0].{nameof(TestChildType.MinLengthFive)}", errors.Keys);
        Assert.Contains($"{nameof(TestType.Children)}[1].{nameof(TestChildType.RequiredCategory)}", errors.Keys);
    }

    [Fact]
    public void All_Errors_In_Descendant_Enumerable_Field_Are_Reported()
    {
        var thingToValidate = new TestTypeWithFields();
        thingToValidate.FieldChildren.Add(new() { MinLengthFive = "123" });
        thingToValidate.FieldChildren.Add(new() { RequiredCategory = null });

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Contains($"{nameof(TestTypeWithFields.FieldChildren)}[0].{nameof(TestChildType.MinLengthFive)}", errors.Keys);
        Assert.Contains($"{nameof(TestTypeWithFields.FieldChildren)}[1].{nameof(TestChildType.RequiredCategory)}", errors.Keys);
    }

    [Fact]
    public void Class_Level_Errors_In_Array_Field_Are_Keyed_By_Item()
    {
        var thingToValidate = new TestTypeWithValidatableArrayField
        {
            Items = new TestClassLevelValidatableOnlyType[] { new(), new() { TwentyOrMore = 12 } }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal($"{nameof(TestTypeWithValidatableArrayField.Items)}[1]", Assert.Single(errors).Key);
    }

    private class TestTypeWithValidatableArrayField
    {
        public TestClassLevelValidatableOnlyType[] Items = Array.Empty<TestClassLevelValidatableOnlyType>();
    }

    [Fact]
    public void Class_Level_Errors_In_Root_Enumerable_Are_Keyed_By_Item()
    {
        var thingToValidate = new List<TestClassLevelValidatableOnlyType>
        {
            new() { TwentyOrMore = 12 },
            new() { TwentyOrMore = 12 },
        };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Contains("[0]", errors.Keys);
        Assert.Contains("[1]", errors.Keys);
    }

    [Fact]
    public void All_Errors_From_Invalid_Item_In_Descendant_Enumerable_Reported()
    {
        var thingToValidate = new TestType();
        thingToValidate.Children.Add(new());
        thingToValidate.Children.Add(new() { RequiredCategory = null, MinLengthFive = "123" });

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Collection(errors,
            entry => Assert.Equal($"{nameof(TestType.Children)}[1].{nameof(TestChildType.RequiredCategory)}", entry.Key),
            entry => Assert.Equal($"{nameof(TestType.Children)}[1].{nameof(TestChildType.MinLengthFive)}", entry.Key));
    }

    [Fact]
    public void Valid_When_Descendant_Invalid_And_Property_Decorated_With_SkipRecursion()
    {
        var thingToValidate = new TestType();
        thingToValidate.Children.Add(new());
        thingToValidate.Children.Add(new() { SkippedChild = new() { RequiredCategory = null } });

        var result = MiniValidator.TryValidate(thingToValidate, recurse: false, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Invalid_When_Descendant_Invalid_And_Property_Is_Required_And_Decorated_With_SkipRecursion()
    {
        var thingToValidate = new TestSkippedChildType();

        var result = MiniValidator.TryValidate(thingToValidate, recurse: false, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    [Fact]
    public void Invalid_When_Derived_Type_Has_Invalid_Inherited_Property()
    {
        var thingToValidate = new TestType { Child = new TestChildTypeDerivative { RequiredCategory = null } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    [Fact]
    public void Invalid_When_Derived_Type_Has_Invalid_Own_Property()
    {
        var thingToValidate = new TestType { Child = new TestChildTypeDerivative { DerivedMinLengthTen = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    [Fact]
    public void Valid_When_Derived_Type_Has_Invalid_Own_Property_With_Recurse_False()
    {
        var thingToValidate = new TestType { Child = new TestChildTypeDerivative { DerivedMinLengthTen = "123" } };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: false, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Invalid_When_ValidatableObject_Child_Validate_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            ValidatableChild = new TestValidatableChildType { TwentyOrMore = 12 }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.ValidatableChild)}.{nameof(TestValidatableType.TwentyOrMore)}", errors.Keys.First());
    }

    [Fact]
    public void Invalid_When_Derived_ValidatableObject_Child_Validate_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            Child = new TestValidatableChildType { TwentyOrMore = 19 }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.Child)}.{nameof(TestValidatableType.TwentyOrMore)}", errors.Keys.First());
    }

    [Fact]
    public void Invalid_When_Derived_Polymorphic_Child_Validate_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            Child = new TestValidatableChildType { MinLengthFive = "123" }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.Child)}.{nameof(TestValidatableChildType.MinLengthFive)}", errors.Keys.First());
    }

    [Fact]
    public void Child_ValidatableObject_Is_Validated_When_Parent_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            TenOrMore = 9,
            ValidatableChild = new() { TwentyOrMore = 12 }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Equal($"{nameof(TestValidatableType.TenOrMore)}", errors.Keys.First());
    }

    [Fact]
    public void Invalid_When_Derived_ValidatableOnlyChild_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            ValidatableOnlyChild = new TestValidatableOnlyType { TwentyOrMore = 12 }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.ValidatableOnlyChild)}.{nameof(TestValidatableOnlyType.TwentyOrMore)}", errors.Keys.First());
    }

    [Fact]
    public void Invalid_When_Polymorphic_ValidatableOnlyChild_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestValidatableOnlyType { TwentyOrMore = 12 }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.PocoChild)}.{nameof(TestValidatableOnlyType.TwentyOrMore)}", errors.Keys.First());
    }

    [Fact]
    public void Invalid_When_Polymorphic_Child_With_Validation_Attributes_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestChildType { MinLengthFive = "123" }
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.PocoChild)}.{nameof(TestChildType.MinLengthFive)}", errors.Keys.First());
    }

    [Fact]
    public void Throws_InvalidOperationException_When_AsyncValidatableOnlyChild_Is_Invalid_Without_Allowing_SyncOverAsync()
    {
        var thingToValidate = new TestTypeWithAsyncChild
        {
            NeedsAsync = new() { TwentyOrMore = 12 }
        };

        Assert.Throws<ArgumentException>(() =>
        {
            var result = MiniValidator.TryValidate(thingToValidate, out var errors);
        });
    }

    [Fact]
    public async Task Invalid_When_AsyncValidatableOnlyChild_Is_Invalid()
    {
        var thingToValidate = new TestTypeWithAsyncChild
        {
            NeedsAsync = new() { TwentyOrMore = 12 }
        };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);

        Assert.False(isValid);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestTypeWithAsyncChild.NeedsAsync)}.{nameof(TestAsyncValidatableChildType.TwentyOrMore)}", errors.Keys.First());
    }

    [Fact]
    public void Invalid_When_AsyncValidatableOnlyChild_Is_Invalid_Allowing_SyncOverAsync()
    {
        var thingToValidate = new TestTypeWithAsyncChild
        {
            NeedsAsync = new() { TwentyOrMore = 12 }
        };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, allowAsync: true, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestTypeWithAsyncChild.NeedsAsync)}.{nameof(TestAsyncValidatableChildType.TwentyOrMore)}", errors.Keys.First());
    }

    [Fact]
    public void Throws_InvalidOperationException_When_Polymorphic_AsyncValidatableOnlyChild_Is_Invalid_Without_Allowing_SyncOverAsync()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestAsyncValidatableChildType { TwentyOrMore = 12 }
        };

        Assert.Throws<InvalidOperationException>(() =>
        {
            var tcs = new TaskCompletionSource<object?>();
            var serviceProvider = new ServiceCollection().AddSingleton<Task>(tcs.Task).BuildServiceProvider();

            try
            {
                var result = MiniValidator.TryValidate(thingToValidate, serviceProvider, out var errors);
            }
            finally
            {
                tcs.SetResult(null);
            }
        });
    }

    [Fact]
    public void Invalid_When_Polymorphic_AsyncValidatableOnlyChild_Is_Invalid_Allowing_SyncOverAsync()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestAsyncValidatableChildType { TwentyOrMore = 12 }
        };

        var result = MiniValidator.TryValidate(thingToValidate, recurse: true, allowAsync: true, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.PocoChild)}.{nameof(TestValidatableOnlyType.TwentyOrMore)}", errors.Keys.First());
    }

    [Fact]
    public async Task Invalid_When_Polymorphic_AsyncValidatableOnlyChild_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            PocoChild = new TestAsyncValidatableChildType { TwentyOrMore = 12 }
        };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);

        Assert.False(isValid);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestValidatableType.PocoChild)}.{nameof(TestAsyncValidatableChildType.TwentyOrMore)}", errors.Keys.First());
    }
    
    [Fact]
    public async Task Throws_When_Validates_With_Recurse_And_Object_Has_Not_Implemented_Property()
    {
        var thingToValidate = new TestTypeWithNotImplementedProperty
        {
            PropertyToBeRequired = "test1"
        };


        await Assert.ThrowsAsync<Exception>(async () => await MiniValidator.TryValidateAsync(thingToValidate, recurse: true));
    }
    
    [Fact]
    public async Task DoesntThrow_When_Validates_Without_Recurse_And_Object_Has_Not_Implemented_Property()
    {
        var thingToValidate = new TestTypeWithNotImplementedProperty
        {
            PropertyToBeRequired = "test1"
        };

        var (isValid, _) = await MiniValidator.TryValidateAsync(thingToValidate, recurse: false);

        Assert.True(isValid);
    }

    [Fact]
    public void Valid_When_Model_Has_Func_Property()
    {
        var result = MiniValidator.TryValidate(new TestTypeWithFuncProperty(), out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Valid_When_Model_Has_JsonSerializerOptions_Property()
    {
        var result = MiniValidator.TryValidate(new TestTypeWithJsonSerializerOptions(), out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Valid_When_Object_Property_Has_JTokenLike_Value_With_Throwing_Getter()
    {
        var thingToValidate = new TestTypeWithObjectPayload
        {
            Payload = new Newtonsoft.Json.Linq.FakeJValue()
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }
}
