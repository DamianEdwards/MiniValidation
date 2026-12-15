using Microsoft.Extensions.DependencyInjection;

namespace MiniValidation.UnitTests;

public class ExternalValidators
{
    [Fact]
    public void Child_Suppression_Skips_External_Validation_But_Preserves_It_For_The_Root()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IValidate<ExternalWidget>, ExternalWidgetNameValidator>()
            .BuildServiceProvider();
        var child = new ExternalWidget { Name = "no" };
        var parent = new { Child = child, Items = new[] { child } };
        var options = new MiniValidationOptions { SuppressChildValidationTypes = new[] { typeof(ExternalWidget) } };

        Assert.False(MiniValidator.TryValidate(parent, services, out _));
        Assert.True(MiniValidator.TryValidate(parent, out var errors, options, services));
        Assert.Empty(errors);
        Assert.False(MiniValidator.TryValidate(child, out errors, options, services));
        Assert.Equal(nameof(ExternalWidget.Name), Assert.Single(errors).Key);
    }

    [Fact]
    public void TryValidate_Uses_External_Sync_Validator()
    {
        var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<ExternalWidget>, ExternalWidgetNameValidator>()
            .BuildServiceProvider();
        var target = new ExternalWidget { Name = "no" };

        var isValid = MiniValidator.TryValidate(target, serviceProvider, out var errors);

        Assert.False(isValid);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(ExternalWidget.Name), entry.Key);
    }

    [Fact]
    public async Task TryValidateAsync_Uses_External_Async_Validator()
    {
        var serviceProvider = new ServiceCollection()
            .AddSingleton<IAsyncValidate<ExternalWidget>, ExternalWidgetAsyncNameValidator>()
            .BuildServiceProvider();
        var target = new ExternalWidget { Name = "no" };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(target, serviceProvider);

        Assert.False(isValid);
        var entry = Assert.Single(errors);
        Assert.Equal(nameof(ExternalWidget.Name), entry.Key);
    }

    [Fact]
    public async Task TryValidateAsync_Aggregates_Async_Self_Validation_And_External_Validation()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IAsyncValidate<TestClassLevelAsyncValidatableOnlyType>, ExternalAsyncThresholdValidator>()
            .BuildServiceProvider();
        var target = new TestClassLevelAsyncValidatableOnlyType { TwentyOrMore = 12 };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(target, serviceProvider);

        Assert.False(isValid);
        Assert.Equal(2, errors.Count);
        Assert.Contains("must have a value greater than 20", Assert.Single(errors[""]));
        Assert.Equal("Value is below the external threshold.", Assert.Single(errors[nameof(target.TwentyOrMore)]));
    }

    [Fact]
    public void TryValidate_Aggregates_Multiple_External_Validators()
    {
        var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<ExternalWidget>, ExternalWidgetNameValidator>()
            .AddSingleton<IValidate<ExternalWidget>, ExternalWidgetCategoryValidator>()
            .BuildServiceProvider();
        var target = new ExternalWidget { Name = "no", Category = "no" };

        var isValid = MiniValidator.TryValidate(target, serviceProvider, out var errors);

        Assert.False(isValid);
        Assert.Equal(2, errors.Count);
        Assert.Contains(nameof(ExternalWidget.Name), errors.Keys);
        Assert.Contains(nameof(ExternalWidget.Category), errors.Keys);
    }

    [Fact]
    public void TryValidate_Resolves_Single_External_Validator_From_ServiceProvider()
    {
        var validator = new ExternalWidgetNameValidator();
        var serviceProvider = new SingleServiceProvider(typeof(IValidate<ExternalWidget>), validator);
        var target = new ExternalWidget { Name = "no" };

        var isValid = MiniValidator.TryValidate(target, serviceProvider, out var errors);

        Assert.False(isValid);
        Assert.Single(errors);
        Assert.Equal(nameof(ExternalWidget.Name), errors.Keys.First());
    }

    [Fact]
    public void TryValidate_Uses_External_Validator_For_Nested_Object()
    {
        var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<SealedExternalChild>, SealedExternalChildValidator>()
            .BuildServiceProvider();
        var target = new ExternalContainer
        {
            Child = new SealedExternalChild { Code = "no" }
        };

        var isValid = MiniValidator.TryValidate(target, serviceProvider, out var errors);

        Assert.False(isValid);
        var entry = Assert.Single(errors);
        Assert.Equal($"{nameof(ExternalContainer.Child)}.{nameof(SealedExternalChild.Code)}", entry.Key);
    }

    [Fact]
    public void TryValidate_Uses_External_Validator_For_Enumerable_Element()
    {
        var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<SealedExternalChild>, SealedExternalChildValidator>()
            .BuildServiceProvider();
        var target = new ExternalCollectionContainer
        {
            Children = new List<SealedExternalChild>
            {
                new() { Code = "no" }
            }
        };

        var isValid = MiniValidator.TryValidate(target, serviceProvider, out var errors);

        Assert.False(isValid);
        var entry = Assert.Single(errors);
        Assert.Equal($"{nameof(ExternalCollectionContainer.Children)}.[0].{nameof(SealedExternalChild.Code)}", entry.Key);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TryValidate_Finds_External_Validator_For_Readonly_Field_When_Recursing(bool recurse)
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<SealedExternalChild>, SealedExternalChildValidator>()
            .BuildServiceProvider();
        var target = new ExternalFieldContainer();

        Assert.False(MiniValidator.RequiresValidation(target.GetType()));
        Assert.Equal(recurse, MiniValidator.RequiresValidation(target.GetType(), serviceProvider, recurse));
        Assert.Equal(!recurse, MiniValidator.TryValidate(target, serviceProvider, recurse, out var errors));
        if (recurse)
        {
            Assert.Equal($"{nameof(ExternalFieldContainer.Child)}.{nameof(SealedExternalChild.Code)}", Assert.Single(errors).Key);
        }
        else
        {
            Assert.Empty(errors);
        }
    }

    [Fact]
    public void TryValidate_Finds_External_Validator_For_Element_Of_Otherwise_Unvalidated_Array_Field()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<SealedExternalChild>, SealedExternalChildValidator>()
            .BuildServiceProvider();
        var target = new ExternalArrayFieldContainer();

        Assert.False(MiniValidator.RequiresValidation(target.GetType()));
        Assert.True(MiniValidator.RequiresValidation(target.GetType(), serviceProvider));
        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));
        Assert.Equal($"{nameof(ExternalArrayFieldContainer.Children)}[1].{nameof(SealedExternalChild.Code)}", Assert.Single(errors).Key);
    }

    [Fact]
    public void TryValidate_Uses_Runtime_Element_Type_In_Otherwise_Unvalidated_Array_Field()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<SealedExternalChild>, SealedExternalChildValidator>()
            .BuildServiceProvider();
        var target = new PolymorphicArrayFieldContainer();

        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));
        Assert.Equal(2, errors.Count);
        Assert.Contains($"{nameof(target.Children)}[0].{nameof(SealedExternalChild.Code)}", errors.Keys);
        Assert.Contains($"{nameof(target.Grid)}[0].{nameof(SealedExternalChild.Code)}", errors.Keys);
    }

    [Fact]
    public void TryValidate_Propagates_Exceptions_From_A_Property_Visited_For_External_Validation()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<SealedExternalChild>, SealedExternalChildValidator>()
            .BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() => MiniValidator.TryValidate(new ThrowingExternalPropertyContainer(), serviceProvider, out _));
    }

    [Fact]
    public void TryValidate_Does_Not_Activate_Validator_For_Null_Property_Or_Read_Unregistered_Property()
    {
        var activations = 0;
        using var serviceProvider = new ServiceCollection()
            .AddTransient<IValidate<SealedExternalChild>>(_ =>
            {
                activations++;
                return new SealedExternalChildValidator();
            })
            .BuildServiceProvider();
        var target = new NullChildContainer();

        Assert.True(MiniValidator.RequiresValidation(target.GetType(), serviceProvider));
        Assert.True(MiniValidator.TryValidate(target, serviceProvider, out var errors));
        Assert.Empty(errors);
        Assert.Equal(0, activations);
    }

    [Fact]
    public void TryValidate_Aggregates_Required_Field_And_External_Errors_For_Array_And_Element()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<FieldWidget>, FieldWidgetValidator>()
            .AddSingleton<IValidate<FieldWidget[]>, FieldWidgetValidator>()
            .BuildServiceProvider();
        var target = new FieldWidgetContainer
        {
            Widgets = new[] { new FieldWidget { Name = null! } }
        };

        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));
        Assert.Equal(2, errors.Count);
        Assert.Equal("At least two widgets are required.", Assert.Single(errors[nameof(target.Widgets)]));
        var memberErrors = errors[$"{nameof(target.Widgets)}[0].{nameof(FieldWidget.Name)}"];
        Assert.Equal(2, memberErrors.Length);
        Assert.Contains(new RequiredAttribute().FormatErrorMessage(nameof(FieldWidget.Name)), memberErrors);
        Assert.Contains("Name is not allowed.", memberErrors);
    }

    [Fact]
    public void TryValidate_Honors_SkipRecursion_On_Fields_With_And_Without_Required_Validation()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<FieldWidget>, FieldWidgetValidator>()
            .AddSingleton<IValidate<SealedExternalChild>, SealedExternalChildValidator>()
            .BuildServiceProvider();
        var target = new SkippedFieldWidgetContainer { RequiredWidget = new() { Name = null! } };

        Assert.True(MiniValidator.TryValidate(target, serviceProvider, out var errors));
        Assert.Empty(errors);

        target.RequiredWidget = null!;
        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out errors));
        Assert.Equal(nameof(target.RequiredWidget), Assert.Single(errors).Key);
    }

    [Fact]
    public void TryValidate_Throws_When_Async_External_Validator_Is_Registered()
    {
        var serviceProvider = new ServiceCollection()
            .AddSingleton<IAsyncValidate<ExternalWidget>, ExternalWidgetAsyncNameValidator>()
            .BuildServiceProvider();
        var target = new ExternalWidget { Name = "no" };

        Assert.Throws<InvalidOperationException>(() => MiniValidator.TryValidate(target, serviceProvider, out _));
    }

    [Fact]
    public void TryValidate_Does_Not_Cache_Transient_External_Validator_Instances()
    {
        TransientExternalValidator.Reset();
        var serviceProvider = new ServiceCollection()
            .AddTransient<IValidate<TransientExternalTarget>, TransientExternalValidator>()
            .BuildServiceProvider();
        var target = new TransientExternalTarget();

        MiniValidator.TryValidate(target, serviceProvider, out var firstErrors);
        MiniValidator.TryValidate(target, serviceProvider, out var secondErrors);

        Assert.Equal("Validator 1", Assert.Single(firstErrors[""]));
        Assert.Equal("Validator 2", Assert.Single(secondErrors[""]));
    }

    [Fact]
    public void TryValidate_Resolves_A_Transient_Validator_Once_Per_Nested_Object()
    {
        TransientExternalValidator.Reset();
        using var serviceProvider = new ServiceCollection()
            .AddTransient<IValidate<TransientExternalTarget>, TransientExternalValidator>()
            .BuildServiceProvider();
        var target = new
        {
            First = new TransientExternalTarget(),
            Second = new TransientExternalTarget()
        };

        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var firstErrors));
        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var secondErrors));

        Assert.Equal(new[] { "Validator 1", "Validator 2" }, firstErrors.Values.SelectMany(errors => errors).OrderBy(error => error));
        Assert.Equal(new[] { "Validator 3", "Validator 4" }, secondErrors.Values.SelectMany(errors => errors).OrderBy(error => error));
    }

    [Fact]
    public void TryValidate_Does_Not_Activate_Another_Transient_For_A_Shared_Child()
    {
        TransientExternalValidator.Reset();
        using var serviceProvider = new ServiceCollection()
            .AddTransient<IValidate<TransientExternalTarget>, TransientExternalValidator>()
            .BuildServiceProvider();
        var child = new TransientExternalTarget();
        var target = new[] { new { Child = child }, new { Child = child } };

        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));
        Assert.Equal("Validator 1", Assert.Single(Assert.Single(errors).Value));
        Assert.False(MiniValidator.TryValidate(child, serviceProvider, out var directErrors));
        Assert.Equal("Validator 2", Assert.Single(directErrors[""]));
    }

    [Fact]
    public void TryValidate_Uses_Correct_Interface_For_Multi_Target_Validator()
    {
        var services = new ServiceCollection();
        services.AddSingleton<MultiTargetExternalValidator>();
        services.AddSingleton<IValidate<FirstExternalTarget>>(sp => sp.GetRequiredService<MultiTargetExternalValidator>());
        services.AddSingleton<IValidate<SecondExternalTarget>>(sp => sp.GetRequiredService<MultiTargetExternalValidator>());
        var serviceProvider = services.BuildServiceProvider();

        MiniValidator.TryValidate(new FirstExternalTarget(), serviceProvider, out var firstErrors);
        MiniValidator.TryValidate(new SecondExternalTarget(), serviceProvider, out var secondErrors);

        Assert.Equal(nameof(FirstExternalTarget.FirstName), firstErrors.Keys.Single());
        Assert.Equal(nameof(SecondExternalTarget.SecondName), secondErrors.Keys.Single());
    }

    [Fact]
    public void TryValidate_Uses_Validator_That_Also_Implements_NonGeneric_Interface()
    {
        var services = new ServiceCollection();
        services.AddSingleton<MarkedExternalValidator>();
        services.AddSingleton<INonGenericValidatorMarker>(sp => sp.GetRequiredService<MarkedExternalValidator>());
        services.AddSingleton<IValidate<MarkedExternalTarget>>(sp => sp.GetRequiredService<MarkedExternalValidator>());
        var serviceProvider = services.BuildServiceProvider();

        var isValid = MiniValidator.TryValidate(new MarkedExternalTarget(), serviceProvider, out var errors);

        Assert.False(isValid);
        Assert.Equal(nameof(MarkedExternalTarget.Value), errors.Keys.Single());
    }

    [Fact]
    public void RequiresValidation_With_ServiceProvider_Accounts_For_External_Validators()
    {
        var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<ExternalOnlyTarget>, ExternalOnlyValidator>()
            .BuildServiceProvider();

        Assert.False(MiniValidator.RequiresValidation(typeof(ExternalOnlyTarget), recurse: false));
        Assert.True(MiniValidator.RequiresValidation(typeof(ExternalOnlyTarget), serviceProvider, recurse: false));
    }

    [Fact]
    public void TryValidate_Visits_Each_Externally_Validated_Object_In_A_Field_Cycle()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<ExternalOnlyTarget>, ExternalOnlyValidator>()
            .BuildServiceProvider();
        var target = new ExternalOnlyTarget { Next = new() };
        target.Next.Next = target;

        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));
        Assert.Equal(2, errors.Count);
        Assert.Single(errors[""]);
        Assert.Single(errors[nameof(target.Next)]);
    }

    private sealed class SingleServiceProvider : IServiceProvider
    {
        private readonly Type _serviceType;
        private readonly object _service;

        public SingleServiceProvider(Type serviceType, object service)
        {
            _serviceType = serviceType;
            _service = service;
        }

        public object? GetService(Type serviceType)
        {
            return serviceType == _serviceType ? _service : null;
        }
    }

    private sealed class ExternalWidget
    {
        public string? Name { get; set; }

        public string? Category { get; set; }
    }

    private sealed class ExternalWidgetNameValidator : IValidate<ExternalWidget>
    {
        public IEnumerable<ValidationResult> Validate(ExternalWidget target, ValidationContext validationContext)
        {
            if (target.Name is null || target.Name.Length < 3)
            {
                yield return new ValidationResult("Name is too short.", new[] { nameof(ExternalWidget.Name) });
            }
        }
    }

    private sealed class ExternalWidgetCategoryValidator : IValidate<ExternalWidget>
    {
        public IEnumerable<ValidationResult> Validate(ExternalWidget target, ValidationContext validationContext)
        {
            if (target.Category is null || target.Category.Length < 3)
            {
                yield return new ValidationResult("Category is too short.", new[] { nameof(ExternalWidget.Category) });
            }
        }
    }

    private sealed class ExternalWidgetAsyncNameValidator : IAsyncValidate<ExternalWidget>
    {
        public async Task<IEnumerable<ValidationResult>> ValidateAsync(ExternalWidget target, ValidationContext validationContext)
        {
            await Task.Yield();

            return target.Name is null || target.Name.Length < 3
                ? new[] { new ValidationResult("Name is too short.", new[] { nameof(ExternalWidget.Name) }) }
                : Enumerable.Empty<ValidationResult>();
        }
    }

    private sealed class ExternalAsyncThresholdValidator : IAsyncValidate<TestClassLevelAsyncValidatableOnlyType>
    {
        public async Task<IEnumerable<ValidationResult>> ValidateAsync(TestClassLevelAsyncValidatableOnlyType target, ValidationContext validationContext)
        {
            await Task.Yield();

            return target.TwentyOrMore < 30
                ? new[] { new ValidationResult("Value is below the external threshold.", new[] { nameof(target.TwentyOrMore) }) }
                : Enumerable.Empty<ValidationResult>();
        }
    }

    private sealed class ExternalContainer
    {
        public SealedExternalChild? Child { get; set; }
    }

    private sealed class ExternalCollectionContainer
    {
        public IEnumerable<SealedExternalChild>? Children { get; set; }
    }

    private sealed unsafe class ExternalFieldContainer
    {
        public readonly SealedExternalChild Child = new() { Code = "no" };

        public int* Pointer = null;

        public SealedExternalChild WriteOnlyChild { set { } }
    }

    private sealed class ExternalArrayFieldContainer
    {
        public SealedExternalChild[] Children = { new() { Code = "valid" }, new() { Code = "no" } };
    }

    private sealed class PolymorphicArrayFieldContainer
    {
        public object[] Children = { new SealedExternalChild { Code = "no" } };
        public SealedExternalChild[,] Grid = { { new() { Code = "no" } } };
    }

    private sealed class ThrowingExternalPropertyContainer
    {
        public SealedExternalChild Child => throw new InvalidOperationException("Failed to load child.");
    }

    private sealed class NullChildContainer
    {
        public SealedExternalChild? Child { get; set; }

        public UnregisteredChild Unregistered => throw new InvalidOperationException("Getter should not be read.");
    }

    private sealed class UnregisteredChild
    {
    }

    private sealed class FieldWidget
    {
        public required string Name;
    }

    private sealed class FieldWidgetContainer
    {
        public FieldWidget[] Widgets = Array.Empty<FieldWidget>();
    }

    private sealed class SkippedFieldWidgetContainer
    {
        [SkipRecursion]
        public SealedExternalChild UnvalidatedChild = new() { Code = "no" };

        [SkipRecursion]
        public required FieldWidget RequiredWidget;
    }

    private sealed class FieldWidgetValidator : IValidate<FieldWidget>, IValidate<FieldWidget[]>
    {
        public IEnumerable<ValidationResult> Validate(FieldWidget target, ValidationContext validationContext)
        {
            yield return new ValidationResult("Name is not allowed.", new[] { nameof(FieldWidget.Name) });
        }

        public IEnumerable<ValidationResult> Validate(FieldWidget[] target, ValidationContext validationContext)
        {
            if (target.Length < 2)
            {
                yield return new ValidationResult("At least two widgets are required.");
            }
        }
    }

    private sealed class SealedExternalChild
    {
        public string? Code { get; set; }
    }

    private sealed class SealedExternalChildValidator : IValidate<SealedExternalChild>
    {
        public IEnumerable<ValidationResult> Validate(SealedExternalChild target, ValidationContext validationContext)
        {
            if (target.Code is null || target.Code.Length < 3)
            {
                yield return new ValidationResult("Code is too short.", new[] { nameof(SealedExternalChild.Code) });
            }
        }
    }

    private sealed class TransientExternalTarget
    {
    }

    private sealed class TransientExternalValidator : IValidate<TransientExternalTarget>
    {
        private static int s_instances;
        private readonly int _instance = System.Threading.Interlocked.Increment(ref s_instances);

        public static void Reset()
        {
            s_instances = 0;
        }

        public IEnumerable<ValidationResult> Validate(TransientExternalTarget target, ValidationContext validationContext)
        {
            yield return new ValidationResult($"Validator {_instance}");
        }
    }

    private sealed class FirstExternalTarget
    {
        public string? FirstName { get; set; }
    }

    private sealed class SecondExternalTarget
    {
        public string? SecondName { get; set; }
    }

    private sealed class MultiTargetExternalValidator : IValidate<FirstExternalTarget>, IValidate<SecondExternalTarget>
    {
        IEnumerable<ValidationResult> IValidate<FirstExternalTarget>.Validate(FirstExternalTarget target, ValidationContext validationContext)
        {
            yield return new ValidationResult("First target is invalid.", new[] { nameof(FirstExternalTarget.FirstName) });
        }

        IEnumerable<ValidationResult> IValidate<SecondExternalTarget>.Validate(SecondExternalTarget target, ValidationContext validationContext)
        {
            yield return new ValidationResult("Second target is invalid.", new[] { nameof(SecondExternalTarget.SecondName) });
        }
    }

    private interface INonGenericValidatorMarker
    {
    }

    private sealed class MarkedExternalTarget
    {
        public string? Value { get; set; }
    }

    private sealed class MarkedExternalValidator : INonGenericValidatorMarker, IValidate<MarkedExternalTarget>
    {
        public IEnumerable<ValidationResult> Validate(MarkedExternalTarget target, ValidationContext validationContext)
        {
            yield return new ValidationResult("Value is invalid.", new[] { nameof(MarkedExternalTarget.Value) });
        }
    }

    private sealed class ExternalOnlyTarget
    {
        public ExternalOnlyTarget? Next;
    }

    private sealed class ExternalOnlyValidator : IValidate<ExternalOnlyTarget>
    {
        public IEnumerable<ValidationResult> Validate(ExternalOnlyTarget target, ValidationContext validationContext)
        {
            yield return new ValidationResult("External only target is invalid.");
        }
    }

    [Theory]
    [InlineData(false, "", "Type error.", false)]
    [InlineData(true, "Name", "External error.", true)]
    public void TryValidate_Runs_External_Validators_After_Type_Attributes(bool typeAttributeSucceeds, string errorKey, string message, bool externalRuns)
    {
        var validator = new TypeAttributedTargetValidator();
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<TypeAttributedTarget>>(validator)
            .BuildServiceProvider();
        var target = new TypeAttributedTarget { TypeAttributeSucceeds = typeAttributeSucceeds };

        Assert.True(MiniValidator.RequiresValidation(typeof(TypeAttributedTarget), serviceProvider));
        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));

        var error = Assert.Single(errors);
        Assert.Equal(errorKey, error.Key);
        Assert.Equal(message, Assert.Single(error.Value));
        Assert.Equal(externalRuns, validator.Calls == 1);
    }

    [Fact]
    public async Task TryValidateAsync_Validates_Children_Of_Type_Attributed_Target_With_External_Validators()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IAsyncValidate<ExternalWidget>, ExternalWidgetAsyncNameValidator>()
            .BuildServiceProvider();
        var target = new TypeAttributedTarget { Child = new ExternalWidget { Name = "no" } };

        var (isValid, errors) = await MiniValidator.TryValidateAsync(target, serviceProvider);

        Assert.False(isValid);
        Assert.Equal(2, errors.Count);
        Assert.Equal("Type error.", Assert.Single(errors[""]));
        Assert.Single(errors["Child.Name"]);
    }

    [Theory]
    [InlineData(false, "Collection type error.")]
    [InlineData(true, "External collection error.")]
    public void TryValidate_Runs_Collection_Validator_Once_For_Type_Attributed_Collection(bool typeAttributeSucceeds, string collectionError)
    {
        var validator = new TypeAttributedCollectionValidator();
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<TypeAttributedCollection>>(validator)
            .AddSingleton<IValidate<ExternalWidget>, ExternalWidgetNameValidator>()
            .BuildServiceProvider();
        var target = new TypeAttributedCollectionHolder
        {
            Items = new TypeAttributedCollection(typeAttributeSucceeds) { new ExternalWidget { Name = "no" } }
        };

        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));

        Assert.Equal(2, errors.Count);
        Assert.Single(errors["Items[0].Name"]);
        Assert.Equal(typeAttributeSucceeds ? 1 : 0, validator.Calls);
        Assert.Equal(collectionError, Assert.Single(errors["Items"]));
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void TryValidate_Uses_External_Validator_For_Active_Union_Case()
    {
        using var serviceProvider = new ServiceCollection()
            .AddSingleton<IValidate<ExternalWidget>, ExternalWidgetNameValidator>()
            .BuildServiceProvider();
        var target = new UnionHolder(new ExternalWidget { Name = "no" }, [42, new ExternalWidget { Name = "no" }]);

        Assert.True(MiniValidator.RequiresValidation(typeof(UnionHolder), serviceProvider));
        Assert.False(MiniValidator.TryValidate(target, serviceProvider, out var errors));

        Assert.Equal(2, errors.Count);
        Assert.Contains("Widget.Value.Name", errors.Keys);
        Assert.Contains("Widgets[1].Value.Name", errors.Keys);
        Assert.True(MiniValidator.TryValidate(new UnionHolder(42, []), serviceProvider, out _));
    }

    private union WidgetUnion(ExternalWidget, int);

    private sealed record UnionHolder(WidgetUnion Widget, WidgetUnion[] Widgets);
#endif

    [TypeAttributedTarget]
    private sealed class TypeAttributedTarget
    {
        public bool TypeAttributeSucceeds { get; init; }

        public ExternalWidget? Child { get; init; }
    }

    [AttributeUsage(AttributeTargets.Class)]
    private sealed class TypeAttributedTargetAttribute : ValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
            ((TypeAttributedTarget)value!).TypeAttributeSucceeds ? ValidationResult.Success : new ValidationResult("Type error.");
    }

    private sealed class TypeAttributedTargetValidator : IValidate<TypeAttributedTarget>
    {
        public int Calls { get; private set; }

        public IEnumerable<ValidationResult> Validate(TypeAttributedTarget target, ValidationContext validationContext)
        {
            Calls++;
            yield return new ValidationResult("External error.", new[] { "Name" });
        }
    }

    private sealed class TypeAttributedCollectionHolder
    {
        public TypeAttributedCollection? Items { get; init; }
    }

    [TypeAttributedCollection]
    private sealed class TypeAttributedCollection : List<ExternalWidget>
    {
        public TypeAttributedCollection(bool typeAttributeSucceeds) => TypeAttributeSucceeds = typeAttributeSucceeds;

        public bool TypeAttributeSucceeds { get; }
    }

    [AttributeUsage(AttributeTargets.Class)]
    private sealed class TypeAttributedCollectionAttribute : ValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
            ((TypeAttributedCollection)value!).TypeAttributeSucceeds ? ValidationResult.Success : new ValidationResult("Collection type error.");
    }

    private sealed class TypeAttributedCollectionValidator : IValidate<TypeAttributedCollection>
    {
        public int Calls { get; private set; }

        public IEnumerable<ValidationResult> Validate(TypeAttributedCollection target, ValidationContext validationContext)
        {
            Calls++;
            yield return new ValidationResult("External collection error.");
        }
    }
}
