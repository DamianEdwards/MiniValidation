#if NET11_0_OR_GREATER
using System.Runtime.CompilerServices;

namespace MiniValidation.UnitTests;

public class UnionValidation
{
    [Fact]
    public void Validates_Active_Case_At_Root_And_In_Members_And_Collections()
    {
        Pet pet = new Cat();

        Assert.True(MiniValidator.RequiresValidation(typeof(Pet)));
        Assert.False(MiniValidator.TryValidate(pet, out var rootErrors));
        Assert.Equal("Value.Name", Assert.Single(rootErrors).Key);

        Assert.False(MiniValidator.TryValidate(new Request(pet, [new Cat()]), out var nestedErrors));
        Assert.Equal(2, nestedErrors.Count);
        Assert.Contains("Pet.Value.Name", nestedErrors.Keys);
        Assert.Contains("Pets[0].Value.Name", nestedErrors.Keys);
    }

    [Fact]
    public void Allows_Valid_And_Empty_Cases_And_Honors_Recursion_Opt_Outs()
    {
        Pet invalid = new Cat();

        Assert.True(MiniValidator.TryValidate<Pet>(new Cat { Name = "Milo" }, out _));
        Assert.True(MiniValidator.TryValidate<Pet>(42, out _));
        Assert.True(MiniValidator.TryValidate(default(Pet), out _));
        Assert.False(MiniValidator.RequiresValidation(typeof(Pet), recurse: false));
        Assert.True(MiniValidator.TryValidate(invalid, recurse: false, out _));
        Assert.True(MiniValidator.TryValidate(new RequestWithoutRecursion(invalid), out _));
    }

    [Fact]
    public async Task Validates_Async_Case_Using_The_Union_Value_Path()
    {
        AsyncPet pet = new AsyncCat();

        Assert.Throws<InvalidOperationException>(() => MiniValidator.TryValidate(pet, out _));
        var (isValid, errors) = await MiniValidator.TryValidateAsync(pet);

        Assert.False(isValid);
        Assert.Equal("Value.Name", Assert.Single(errors).Key);
    }

    [Fact]
    public void Validates_Custom_Union()
    {
        var request = new CustomRequest(new CustomPet(new Cat()));

        Assert.True(MiniValidator.RequiresValidation(typeof(CustomRequest)));
        Assert.False(MiniValidator.TryValidate(request, out var errors));
        Assert.Equal("Pet.Value.Name", Assert.Single(errors).Key);
    }

    private union Pet(Cat, int);
    private union AsyncPet(AsyncCat, int);

    private sealed class Cat
    {
        [Required]
        public string? Name { get; set; }
    }

    private sealed class AsyncCat : IAsyncValidatableObject
    {
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
            throw new InvalidOperationException();

        public async IAsyncEnumerable<ValidationResult> ValidateAsync(
            ValidationContext validationContext, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return new ValidationResult("The name is required.", ["Name"]);
        }
    }

    [Union]
    private readonly struct CustomPet(Cat cat) : IUnion
    {
        public object Value => cat;
    }

    private sealed record Request(Pet Pet, Pet[] Pets);
    private sealed record RequestWithoutRecursion([property: SkipRecursion] Pet Pet);
    private sealed record CustomRequest(CustomPet Pet);
}
#endif
