using Microsoft.Extensions.DependencyInjection;

namespace MiniValidation.UnitTests;

public class TryValidate
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Invalid_When_Type_Attribute_Is_The_Only_Validator(bool recurse)
    {
        Assert.True(MiniValidator.RequiresValidation(typeof(TypeAttributeOnlyModel), recurse));
        Assert.False(MiniValidator.TryValidate(new TypeAttributeOnlyModel(), recurse, out var errors));
        var error = Assert.Single(errors);
        Assert.Equal("", error.Key);
        Assert.Equal("Invalid object.", Assert.Single(error.Value));
    }

    [Theory]
    [InlineData(null, false, "Name", false)]
    [InlineData("name", false, "Name", false)]
    [InlineData("name", true, "", true)]
    public void Type_Validation_Short_Circuits_Only_Following_Local_Validators(
        string? name, bool typeAttributeSucceeds, string errorKey, bool callbackRuns)
    {
        var model = new StagedValidationModel { Name = name, TypeAttributeSucceeds = typeAttributeSucceeds };

        Assert.False(MiniValidator.TryValidate(model, out var errors));
        var error = Assert.Single(errors);
        Assert.Equal(errorKey, error.Key);
        Assert.Equal(name is null ? "Missing name." : typeAttributeSucceeds ? "Callback error." : "Type error.", Assert.Single(error.Value));
        Assert.Equal(name is not null, model.TypeAttributeRan);
        Assert.Equal(callbackRuns, model.CallbackRan);
    }

    [Fact]
    public void Invalid_Descendant_Does_Not_Skip_Parent_Validation_Callback()
    {
        var model = new StagedValidationModel { Name = "name", TypeAttributeSucceeds = true, Child = new() };

        Assert.False(MiniValidator.TryValidate(model, out var errors));
        Assert.True(model.TypeAttributeRan);
        Assert.True(model.CallbackRan);
        Assert.Equal(2, errors.Count);
        Assert.Equal("Callback error.", Assert.Single(errors[""]));
        Assert.Equal("Invalid object.", Assert.Single(errors[nameof(StagedValidationModel.Child)]));
    }

    [StagedValidation]
    private sealed class StagedValidationModel : IValidatableObject
    {
        [Required(ErrorMessage = "Missing name."), Display(Name = "Member display")]
        public string? Name { get; init; }

        public TypeAttributeOnlyModel? Child { get; init; }
        public bool TypeAttributeSucceeds { get; init; }
        public bool TypeAttributeRan { get; set; }
        public bool CallbackRan { get; private set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            CallbackRan = true;
            yield return new ValidationResult("Callback error.");
        }
    }

    [AttributeUsage(AttributeTargets.Class)]
    private sealed class StagedValidationAttribute : ValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            var model = Assert.IsType<StagedValidationModel>(value);
            Assert.Same(model, validationContext.ObjectInstance);
            Assert.Null(validationContext.MemberName);
            Assert.Equal(nameof(StagedValidationModel), validationContext.DisplayName);
            model.TypeAttributeRan = true;
            return model.TypeAttributeSucceeds
                ? ValidationResult.Success
                : new ValidationResult("Type error.", new[] { nameof(StagedValidationModel.Name) });
        }
    }

#nullable disable
    [Fact]
    public void Throws_ANE_For_Null_Target()
    {
        TestType thingToValidate = null;

        Assert.Throws<ArgumentNullException>(() =>
            MiniValidator.TryValidate(thingToValidate, out var errors));
    }
#nullable enable

    [Fact]
    public void RequiredValidator_Invalid_When_Null()
    {
        var thingToValidate = new TestType { RequiredName = null };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestType.RequiredName), entry.Key);
    }

    [Fact]
    public void RequiredValidator_Invalid_When_Empty()
    {
        var thingToValidate = new TestType { RequiredName = string.Empty };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestType.RequiredName), entry.Key);
    }

    [Fact]
    public void RequiredValidator_Valid_When_NonEmpty_Value()
    {
        var thingToValidate = new TestType { RequiredName = "test" };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void RequiredValidator_Invalid_When_Field_Null()
    {
        var thingToValidate = new TestTypeWithFields { RequiredField = null };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestTypeWithFields.RequiredField), entry.Key);
    }

    [Fact]
    public void RequiredValidator_Invalid_When_Only_Field_Is_Self_Referencing()
    {
        var thingToValidate = new TestTypeWithRequiredSelfField();

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(nameof(TestTypeWithRequiredSelfField.Next), Assert.Single(errors).Key);
    }

    [Fact]
    public void TryValidate_Ignores_Write_Only_Property()
    {
        var result = MiniValidator.TryValidate(new TestTypeWithWriteOnlyProperty(), out var errors);

        Assert.False(result);
        Assert.Equal(nameof(TestTypeWithWriteOnlyProperty.Name), Assert.Single(errors).Key);
    }

    [Fact]
    public void TryValidate_Ignores_Pointer_Field()
    {
        var result = MiniValidator.TryValidate(new TestTypeWithPointerField(), out var errors);

        Assert.False(result);
        Assert.Equal(nameof(TestTypeWithPointerField.Name), Assert.Single(errors).Key);
    }

    [Fact]
    public void Validator_DisplayAttribute_Name_Used_In_Error_Message_For_Field()
    {
        var thingToValidate = new TestTypeWithFields { RequiredFieldWithDisplay = null };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        var error = Assert.Single(entry.Value);
        Assert.Contains("Required field", error);
    }

    [Fact]
    public void NonRequiredValidator_Invalid_When_Invalid()
    {
        var thingToValidate = new TestType { TenOrMore = 5 };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestType.TenOrMore), entry.Key);
    }

    [Fact]
    public void NonRequiredValidator_Valid_When_Valid()
    {
        var thingToValidate = new TestType { TenOrMore = 11 };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

#if NET6_0_OR_GREATER
    [Fact]
    public void NonRequiredValidator_Valid_When_Valid_On_Record()
    {
        var thingToValidate = new TestRecordType(TenOrMore: 11);

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void NonRequiredValidator_Invalid_When_Invalid_On_Record()
    {
        var thingToValidate = new TestRecordType(TenOrMore: 9);

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }
#endif

    [Fact]
    public void MultipleValidators_Valid_When_All_Valid()
    {
        var thingToValidate = new TestType { RequiredName = "test", TenOrMore = 11 };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void MultipleValidators_Invalid_When_First_Invalid()
    {
        var thingToValidate = new TestType { RequiredName = null, TenOrMore = 11 };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    [Fact]
    public void MultipleValidators_Invalid_When_One_Other_Than_First_Invalid()
    {
        var thingToValidate = new TestType { RequiredName = "test", TenOrMore = 5 };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    [Fact]
    public void MultipleValidators_Invalid_When_All_Invalid()
    {
        var thingToValidate = new TestType { RequiredName = null, TenOrMore = 5 };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void Validator_DisplayAttribute_Name_Used_In_Error_Message()
    {
        var thingToValidate = new TestType { RequiredNameWithDisplay = null };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        var error = Assert.Single(entry.Value);
        Assert.Contains("Required name", error);
    }

#if NET6_0_OR_GREATER
    [Fact]
    public void Validator_DisplayAttribute_Name_Used_In_Error_Message_For_Record()
    {
        var thingToValidate = new TestRecordType("");

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        var error = Assert.Single(entry.Value);
        Assert.Contains("Required name", error);
    }
#endif

    [Fact]
    public void List_Invalid_When_Entry_Invalid()
    {
        var collectionToValidate = new List<TestType> { new() { RequiredName = null } };

        var result = MiniValidator.TryValidate(collectionToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    public static TheoryData<object> PrimitiveValues
        => new() {
        new object[] { "A string" },
        new object[] { 'c' },
        new object[] { 100 },
        new object[] { 100.2 },
        new object[] { 100.2m },
        new object[] { (long)100 },
        new object[] { true },
        new object[] { new DateTime(2021, 01, 01) },
        new object[] { new DateTimeOffset(2021, 01, 01, 0, 0, 0, TimeSpan.FromHours(1)) },
#if NET6_0_OR_GREATER
        new object[] { new DateOnly(2021, 01, 01) },
        new object[] { new TimeOnly(0, 0) },
#endif
        new object[] { StringComparison.OrdinalIgnoreCase },
        new object?[] { new int?(1) },
    };

    [Theory]
#pragma warning disable xUnit1045 // Avoid using TheoryData type arguments that might not be serializable
    [MemberData(nameof(PrimitiveValues))]
#pragma warning restore xUnit1045 // Avoid using TheoryData type arguments that might not be serializable
    public void Valid_When_Target_Is_Not_Complex(object thingToValidate)
    {
        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Struct_Valid_When_Valid()
    {
        var thingToValidate = new TestStruct();

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Struct_Invalid_When_Invalid()
    {
        var thingToValidate = new TestStruct { RequiredName = null };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
    }

    [Fact]
    public void ReadonlyStructWithFields_Invalid_When_Invalid()
    {
        var thingToValidate = new TestReadonlyStructWithFields(requiredField: null, tenOrMoreField: 5);

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Contains(nameof(TestReadonlyStructWithFields.RequiredField), errors.Keys);
        Assert.Contains(nameof(TestReadonlyStructWithFields.TenOrMoreField), errors.Keys);
    }

    [Fact]
    public void RequiresValidation_True_When_Field_Has_ValidationAttribute()
    {
        var result = MiniValidator.RequiresValidation(typeof(TestTypeWithFields), recurse: false);

        Assert.True(result);
    }

    [Fact]
    public void Duplicate_Member_Names_Aggregate_Field_And_Property_Errors()
    {
        var thingToValidate = new TestTypeWithHiddenRequiredField();

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestTypeWithHiddenRequiredField.Name), entry.Key);
        Assert.Equal(2, entry.Value.Length);
    }

    [Fact]
    public void Invalid_When_ValidatableObject_Validate_Is_Invalid()
    {
        var thingToValidate = new TestValidatableType
        {
            TwentyOrMore = 12
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal(nameof(TestValidatableType.TwentyOrMore), errors.Keys.First());
    }

    [Fact]
    public void Invalid_When_ValidatableObject_Has_Invalid_Attributes()
    {
        var thingToValidate = new TestValidatableType
        {
            TenOrMore = 9
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal(nameof(TestValidatableType.TenOrMore), errors.Keys.First());
    }

    [Fact]
    public void ValidatableObject_Validate_Member_Errors_Are_Aggregated_With_Invalid_Attributes()
    {
        var thingToValidate = new TestValidatableType
        {
            TenOrMore = 9,
            TwentyOrMore = 12
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Contains(nameof(TestValidatableType.TenOrMore), errors.Keys);
        Assert.Contains(nameof(TestValidatableType.TwentyOrMore), errors.Keys);
    }

    [Fact]
    public void ValidatableObject_Validate_Class_Level_Errors_Are_Aggregated_With_Invalid_Attributes()
    {
        var thingToValidate = new TestTypeWithClassLevelValidation
        {
            RequiredName = null,
            IsValid = false
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(2, errors.Count);
        Assert.Contains(nameof(TestTypeWithClassLevelValidation.RequiredName), errors.Keys);
        Assert.Contains("", errors.Keys);
    }

    [Fact]
    public void Invalid_When_ValidatableObject_With_Class_Level_Only_Is_Invalid()
    {
        var thingToValidate = new TestClassLevelValidatableOnlyType
        {
            TwentyOrMore = 12
        };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal("", errors.Keys.First());
    }

    [Fact]
    public async Task Invalid_When_AsyncValidatableObject_With_Class_Level_Only_Is_Invalid()
    {
        var thingToValidate = new TestClassLevelAsyncValidatableOnlyType
        {
            TwentyOrMore = 12
        };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate, true);

        Assert.False(isValid);
        Assert.Single(errors);
        Assert.Equal("", errors.Keys.First());
    }

    [Fact]
    public void Throws_ArgumentException_When_TryValidate_Called_On_Target_Requiring_Async()
    {
        var thingToValidate = new TestClassLevelAsyncValidatableOnlyType
        {
            TwentyOrMore = 12
        };

        Assert.Throws<ArgumentException>("target", () =>
        {
            var isValid = MiniValidator.TryValidate(thingToValidate, out var errors);
        });
    }

    [Fact]
    public void Valid_When_Target_Has_Required_Uri_Property()
    {
        var thingToValidate = new ClassWithUri { BaseAddress = new("https://example.com") };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Valid_When_Target_Has_Required_Uri_Property_With_UriKind_Relative_Value()
    {
        var thingToValidate = new ClassWithUri { BaseAddress = new("/a/relative/path", UriKind.Relative) };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Invalid_When_Target_Has_Required_Uri_Property_With_Null_Value()
    {
        var thingToValidate = new ClassWithUri();

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal(nameof(ClassWithUri.BaseAddress), errors.Keys.First());
    }

    [Fact]
    public void TryValidate_With_ServiceProvider()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TestService>();
        var serviceProvider = serviceCollection.BuildServiceProvider();

        var thingToValidate = new TestClassLevelValidatableOnlyTypeWithServiceProvider();

        var result = MiniValidator.TryValidate(thingToValidate, serviceProvider, out var errors);
        Assert.True(result);

        errors.Clear();
        result = MiniValidator.TryValidate(thingToValidate, out errors);
        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal(nameof(IServiceProvider), errors.Keys.First());
    }

    [Fact]
    public async Task TryValidateAsync_With_ServiceProvider()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TestService>();
        var serviceProvider = serviceCollection.BuildServiceProvider();

        var thingToValidate = new TestClassLevelValidatableOnlyTypeWithServiceProvider();

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate, serviceProvider);

        Assert.True(isValid);
        Assert.Empty(errors);

        errors.Clear();
        (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);
        Assert.False(isValid);
        Assert.Single(errors);
        Assert.Equal(nameof(IServiceProvider), errors.Keys.First());
    }

    [Fact]
    public void TryValidate_Enumerable_With_ServiceProvider()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TestService>();
        var serviceProvider = serviceCollection.BuildServiceProvider();

        var thingToValidate = new TestClassWithEnumerable<TestClassLevelValidatableOnlyTypeWithServiceProvider>
        {
            Enumerable = new List<TestClassLevelValidatableOnlyTypeWithServiceProvider>
            {
                new()
            }
        };

        var result = MiniValidator.TryValidate(thingToValidate, serviceProvider, out var errors);
        Assert.True(result);

        errors.Clear();
        result = MiniValidator.TryValidate(thingToValidate, out errors);
        Assert.False(result);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestClassWithEnumerable<object>.Enumerable)}.[0].{nameof(IServiceProvider)}", errors.Keys.First());
    }

    [Fact]
    public async Task TryValidateAsync_Enumerable_With_ServiceProvider()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TestService>();
        var serviceProvider = serviceCollection.BuildServiceProvider();

        var thingToValidate = new TestClassWithEnumerable<TestClassLevelValidatableOnlyTypeWithServiceProvider>
        {
            Enumerable = new List<TestClassLevelValidatableOnlyTypeWithServiceProvider>
            {
                new()
            }
        };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate, serviceProvider);
        Assert.True(isValid);

        errors.Clear();
        (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);
        Assert.False(isValid);
        Assert.Single(errors);
        Assert.Equal($"{nameof(TestClassWithEnumerable<object>.Enumerable)}.[0].{nameof(IServiceProvider)}", errors.Keys.First());
    }

    [Fact]
    public async Task TryValidateAsync_With_Attribute_Attached_Via_TypeDescriptor()
    {
        typeof(TestTypeForTypeDescriptor).AttachAttribute(
                nameof(TestTypeForTypeDescriptor.PropertyToBeRequired),
                _ => new RequiredAttribute());

        var thingToValidate = new TestTypeForTypeDescriptor();

        var (isValid, errors) = await MiniValidator.TryValidateAsync(thingToValidate);

        Assert.False(isValid);
        Assert.Equal(2, errors.Count);

        Assert.Single(errors["PropertyToBeRequired"]);
        Assert.Single(errors["AnotherProperty"]);
    }

    [Fact]
    public void TryValidate_Does_Not_Duplicate_Validation_Attributes_From_TypeDescriptor()
    {
        var thingToValidate = new TestTypeWithMinLength { ErrorCode = "12" };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestTypeWithMinLength.ErrorCode), entry.Key);
        Assert.Single(entry.Value);
    }

    [Fact]
    public void TryValidate_Preserves_Multiple_Distinct_Validation_Attributes_Of_Same_Type()
    {
        var thingToValidate = new TestTypeWithMultipleSameTypeValidationAttributes();

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestTypeWithMultipleSameTypeValidationAttributes.Name), entry.Key);
        Assert.Equal(new[] { "Invalid.", "Invalid." }, entry.Value);
    }

    [Fact]
    public void TryValidate_Preserves_Distinct_Validation_Attribute_Attached_Via_TypeDescriptor()
    {
        typeof(TestTypeWithMinLengthAndTypeDescriptorAttribute).AttachAttribute(
            nameof(TestTypeWithMinLengthAndTypeDescriptorAttribute.ErrorCode),
            _ => new MinLengthAttribute(5));

        var thingToValidate = new TestTypeWithMinLengthAndTypeDescriptorAttribute { ErrorCode = "12" };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestTypeWithMinLengthAndTypeDescriptorAttribute.ErrorCode), entry.Key);
        Assert.Equal(2, entry.Value.Length);
    }

    class TestTypeWithMinLength
    {
        [MinLength(3)]
        public string? ErrorCode { get; set; }
    }

    class TestTypeWithMinLengthAndTypeDescriptorAttribute
    {
        [MinLength(3)]
        public string? ErrorCode { get; set; }
    }

    class TestTypeWithMultipleSameTypeValidationAttributes
    {
        [AlwaysInvalid("First")]
        [AlwaysInvalid("Second")]
        public string? Name { get; set; }
    }

    [AttributeUsage(AttributeTargets.Property, AllowMultiple = true)]
    class AlwaysInvalidAttribute : ValidationAttribute
    {
        public AlwaysInvalidAttribute(string id)
        {
            Id = id;
            ErrorMessage = "Invalid.";
        }

        public string Id { get; }

        public override bool IsValid(object? value) => false;
    }

    class TestTypeWithRequiredProperty
    {
        [Required]
        public string? Name { get; set; }
    }

    class TestTypeWithHiddenRequiredField : TestTypeWithRequiredProperty
    {
        [Required]
        public new string? Name = null;
    }

    class TestTypeWithRequiredSelfField
    {
        [Required]
        public TestTypeWithRequiredSelfField? Next = null;
    }

    class TestTypeWithWriteOnlyProperty
    {
        [Required]
        public string? Name { get; set; }

        public int Value { set { } }
    }

    unsafe class TestTypeWithPointerField
    {
        [Required]
        public string? Name { get; set; }

        public int* Pointer = null;
    }

    [Fact]
    public void Required_Modifier_On_Field_Only_Validates_NonNullable_Reference_Types()
    {
        var thingToValidate = new TestTypeWithRequiredModifierFields { Name = null!, OptionalName = null, Count = 0 };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        Assert.Equal(nameof(TestTypeWithRequiredModifierFields.Name), Assert.Single(errors).Key);
    }

    class TestTypeWithRequiredModifierFields
    {
        public required string Name;
        public required string? OptionalName;
        public required int Count;
    }

    [Fact]
    public void RequiredMemberAttribute_On_NonNullable_Member_Treated_As_Required()
    {
        var thingToValidate = new TestTypeWithNonNullableRequiredMember { Name = null! };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.False(result);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(TestTypeWithNonNullableRequiredMember.Name), entry.Key);
    }

    [Fact]
    public void RequiredMemberAttribute_On_Nullable_Members_Ignored()
    {
        var thingToValidate = new TestTypeWithNullableRequiredMembers { Name = null, Count = null };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Unrelated_RequiredMemberAttribute_Does_Not_Add_Required_Validation()
    {
        var thingToValidate = new TestTypeWithCustomRequiredMemberAttr { Name = null! };

        var result = MiniValidator.TryValidate(thingToValidate, out var errors);

        Assert.True(result);
        Assert.Empty(errors);
    }

    [Fact]
    public void Required_Value_Types_Do_Not_Trigger_RequiresValidation()
    {
        Assert.False(MiniValidator.RequiresValidation(typeof(TestTypeWithRequiredValueType)));
        Assert.False(MiniValidator.RequiresValidation(typeof(TestTypeWithNullableRequiredMembers)));
    }

    [Fact]
    public void RequiredMemberAttribute_With_AllowNull_Or_MaybeNull_Ignored()
    {
        var thingToValidate = new TestTypeWithAllowNullRequiredMember { Value = null! };
        var result = MiniValidator.TryValidate(thingToValidate, out var errors);
        Assert.True(result);
        Assert.Empty(errors);

        var thingToValidateMaybeNull = new TestTypeWithMaybeNullRequiredMember { Value = null! };
        var resultMaybeNull = MiniValidator.TryValidate(thingToValidateMaybeNull, out errors);
        Assert.True(resultMaybeNull);
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Required_SelfReferencing_Member_Is_Validated(bool recurse)
    {
        var node = new TestNode { Next = null! };

        Assert.True(MiniValidator.RequiresValidation(typeof(TestNode), recurse));
        Assert.False(MiniValidator.TryValidate(node, recurse, out var errors));
        Assert.Equal(nameof(TestNode.Next), Assert.Single(errors).Key);
    }

    [Fact]
    public void Explicit_RequiredAttribute_Takes_Precedence_Over_Required_Modifier()
    {
        var model = new TestTypeWithExplicitRequiredAttribute { Name = "" };

        Assert.True(MiniValidator.TryValidate(model, out var errors));
        Assert.Empty(errors);
    }

    class TestTypeWithNonNullableRequiredMember
    {
        public required string Name { get; set; }
    }

    class TestTypeWithAllowNullRequiredMember
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public required string Value { get; set; }
    }

    class TestTypeWithMaybeNullRequiredMember
    {
        [System.Diagnostics.CodeAnalysis.MaybeNull]
        public required string Value { get; set; }
    }

    class TestTypeWithNullableRequiredMembers
    {
        public required string? Name { get; set; }
        public required int? Count { get; set; }
    }

    class TestTypeWithRequiredValueType
    {
        public required int Value { get; set; }
    }

    class TestTypeWithCustomRequiredMemberAttr
    {
        [RequiredMember]
        public string Name { get; set; } = "";
    }

    [AttributeUsage(AttributeTargets.Property)]
    class RequiredMemberAttribute : Attribute { }

    sealed class TestNode
    {
        public required TestNode Next { get; init; }
    }

    class TestTypeWithExplicitRequiredAttribute
    {
        [Required(AllowEmptyStrings = true)]
        public required string Name { get; init; }
    }
}
