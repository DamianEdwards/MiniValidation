using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using MiniValidation;

[MemoryDiagnoser]
public class ValidationBenchmarks : IDisposable
{
    private readonly Empty _empty = new();
    private readonly RequiredValue _required = new() { Name = "valid" };
    private readonly RequiredValue _requiredInvalid = new();
    private readonly Shallow _shallow = new();
    private readonly Shallow _shallowInvalid = new() { Name = "" };
    private readonly Node _graph = CreateGraph(false);
    private readonly Node _graphInvalid = CreateGraph(true);
    private readonly Node _shallowGraph = new() { Child = new() };
    private readonly Node _shallowGraphInvalid = new() { Child = new() { Name = "" } };
    private readonly Node _graphManyErrors = CreateGraph(true);
    private readonly RequiredValue[] _array = CreateItems(false);
    private readonly RequiredValue[] _arrayInvalid = CreateItems(true);
    private readonly RequiredValue[] _arrayManyErrors = CreateItems(true);
    private readonly List<RequiredValue> _list = new(CreateItems(false));
    private readonly List<RequiredValue> _listInvalid = new(CreateItems(true));
    private readonly AsyncValue _async = new();
    private readonly AsyncValue _asyncYielding = new() { Yield = true };
    private readonly ServiceProvider _emptyProvider = new ServiceCollection().BuildServiceProvider();
    private readonly ServiceProvider _provider = new ServiceCollection().AddSingleton<IValidate<RequiredValue>, ExternalValidator>().BuildServiceProvider();
    private readonly MiniValidationOptions _json = new() { JsonSerializerOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase } };
    private readonly MiniValidationOptions _declared = new() { EnablePolymorphicTraversal = false };

    [GlobalSetup]
    public void Initialize()
    {
        for (var node = _graphManyErrors; node is not null; node = node.Child)
        {
            node.Name = "";
        }
        foreach (var item in _arrayManyErrors)
        {
            item.Name = "";
        }
        // Keep model construction and metadata discovery outside the measured operation.
        Assert(NothingToValidate(), true);
        Assert(ValidRequired(), true);
        Assert(InvalidRequired(), false);
        Assert(ShallowValid(), true);
        Assert(ShallowOneError(), false);
        Assert(GraphValid(), true);
        Assert(GraphOneError(), false);
        Assert(ShallowGraphValid(), true);
        Assert(ShallowGraphOneError(), false);
        Assert(GraphManyErrors(), false);
        Assert(ArrayValid(), true);
        Assert(ArrayOneError(), false);
        Assert(ArrayManyErrors(), false);
        Assert(ListValid(), true);
        Assert(ListOneError(), false);
        Assert(ValidWithEmptyProvider(), true);
        Assert(ValidWithExternalValidator(), true);
        Assert(InvalidWithExternalValidator(), false);
        Assert(GraphJsonValid(), true);
        Assert(GraphJsonOneError(), false);
        Assert(GraphDeclaredValid(), true);
        Assert(AsyncCompleted().GetAwaiter().GetResult().IsValid, true);
        Assert(AsyncYielding().GetAwaiter().GetResult().IsValid, true);
        MiniValidator.TryValidate(_shallowGraphInvalid, out var shallowErrors);
        MiniValidator.TryValidate(_graphInvalid, out var graphErrors);
        MiniValidator.TryValidate(_graphManyErrors, out var graphManyErrors);
        MiniValidator.TryValidate(_arrayInvalid, out var arrayErrors);
        MiniValidator.TryValidate(_arrayManyErrors, out var arrayManyErrors);
        Assert(shallowErrors.Count == 1 && shallowErrors.ContainsKey("Child.Name"), true);
        Assert(graphErrors.Count == 1 && graphErrors.ContainsKey(string.Concat(Enumerable.Repeat("Child.", 15)) + "Name"), true);
        Assert(graphManyErrors.Count == 16, true);
        Assert(arrayErrors.Count == 1 && arrayErrors.ContainsKey("[31].Name"), true);
        Assert(arrayManyErrors.Count == 32, true);

        static void Assert(bool actual, bool expected)
        {
            if (actual != expected)
            {
                throw new InvalidOperationException("Benchmark fixture did not produce its expected validation result.");
            }
        }
    }

    [Benchmark] public bool NothingToValidate() => MiniValidator.TryValidate(_empty, out _);
    [Benchmark] public bool ValidRequired() => MiniValidator.TryValidate(_required, recurse: false, out _);
    [Benchmark] public bool InvalidRequired() => MiniValidator.TryValidate(_requiredInvalid, recurse: false, out _);
    [Benchmark] public bool ShallowValid() => MiniValidator.TryValidate(_shallow, out _);
    [Benchmark] public bool ShallowOneError() => MiniValidator.TryValidate(_shallowInvalid, out _);
    [Benchmark] public bool GraphValid() => MiniValidator.TryValidate(_graph, out _);
    [Benchmark] public bool GraphOneError() => MiniValidator.TryValidate(_graphInvalid, out _);
    [Benchmark] public bool ShallowGraphValid() => MiniValidator.TryValidate(_shallowGraph, out _);
    [Benchmark] public bool ShallowGraphOneError() => MiniValidator.TryValidate(_shallowGraphInvalid, out _);
    [Benchmark] public bool GraphManyErrors() => MiniValidator.TryValidate(_graphManyErrors, out _);
    [Benchmark] public bool ArrayValid() => MiniValidator.TryValidate(_array, out _);
    [Benchmark] public bool ArrayOneError() => MiniValidator.TryValidate(_arrayInvalid, out _);
    [Benchmark] public bool ArrayManyErrors() => MiniValidator.TryValidate(_arrayManyErrors, out _);
    [Benchmark] public bool ListValid() => MiniValidator.TryValidate(_list, out _);
    [Benchmark] public bool ListOneError() => MiniValidator.TryValidate(_listInvalid, out _);
    [Benchmark] public bool ValidWithEmptyProvider() => MiniValidator.TryValidate(_required, _emptyProvider, out _);
    [Benchmark] public bool ValidWithExternalValidator() => MiniValidator.TryValidate(_required, _provider, out _);
    [Benchmark] public bool InvalidWithExternalValidator() => MiniValidator.TryValidate(_requiredInvalid, _provider, out _);
    [Benchmark] public bool GraphJsonValid() => MiniValidator.TryValidate(_graph, out _, _json);
    [Benchmark] public bool GraphJsonOneError() => MiniValidator.TryValidate(_graphInvalid, out _, _json);
    [Benchmark] public bool GraphDeclaredValid() => MiniValidator.TryValidate(_graph, out _, _declared);
    [Benchmark] public ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> AsyncCompleted() => MiniValidator.TryValidateAsync(_async);
    [Benchmark] public ValueTask<(bool IsValid, IDictionary<string, string[]> Errors)> AsyncYielding() => MiniValidator.TryValidateAsync(_asyncYielding);

    public void RunScenario(string scenario)
    {
        var result = scenario switch
        {
            nameof(ValidRequired) => ValidRequired(),
            nameof(ShallowValid) => ShallowValid(),
            nameof(GraphValid) => GraphValid(),
            nameof(ArrayValid) => ArrayValid(),
            nameof(ValidWithExternalValidator) => ValidWithExternalValidator(),
            nameof(AsyncCompleted) => AsyncCompleted().GetAwaiter().GetResult().IsValid,
            _ => throw new ArgumentException($"Unknown profile scenario '{scenario}'.", nameof(scenario))
        };
        if (!result)
        {
            throw new InvalidOperationException("Valid profiling fixture failed validation.");
        }
    }

    private static Node CreateGraph(bool invalid)
    {
        var node = new Node { Name = invalid ? "" : "valid" };
        for (var i = 1; i < 16; i++)
        {
            node = new Node { Child = node };
        }
        return node;
    }

    private static RequiredValue[] CreateItems(bool invalid)
    {
        var items = new RequiredValue[32];
        for (var i = 0; i < items.Length; i++)
        {
            items[i] = new RequiredValue { Name = invalid && i == items.Length - 1 ? "" : "valid" };
        }
        return items;
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _emptyProvider.Dispose();
        _provider.Dispose();
        GC.SuppressFinalize(this);
    }

    public sealed class Empty
    {
        public int Id { get; set; }
        public string Name { get; set; } = "valid";
    }

    public sealed class RequiredValue
    {
        [Required] public string Name { get; set; } = "";
    }

    public sealed class Shallow
    {
        [Required, StringLength(64)] public string Name { get; set; } = "valid";
        [Range(1, 100)] public int Quantity { get; set; } = 42;
        [Required] public string Code { get; set; } = "ABC";
    }

    public sealed class Node
    {
        [Required] public string Name { get; set; } = "valid";
        public Node? Child { get; set; }
    }

    public sealed class AsyncValue : IAsyncValidatableObject
    {
        public bool Yield { get; init; }
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) => Array.Empty<ValidationResult>();
        public async IAsyncEnumerable<ValidationResult> ValidateAsync(ValidationContext validationContext, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (Yield)
            {
                await Task.Yield();
            }
            cancellationToken.ThrowIfCancellationRequested();
            yield break;
        }
    }

    private sealed class ExternalValidator : IValidate<RequiredValue>
    {
        public IEnumerable<ValidationResult> Validate(RequiredValue target, ValidationContext validationContext) => Array.Empty<ValidationResult>();
    }
}
