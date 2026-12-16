using System.Diagnostics;
using BenchmarkDotNet.Running;

if (args.Length == 3 && args[0] == "--profile")
{
    var scenario = args[1];
    var duration = args[2];
    using var benchmarks = new ValidationBenchmarks();
    benchmarks.Initialize();
    var seconds = int.Parse(duration, System.Globalization.CultureInfo.InvariantCulture);
    for (var i = 0; i < 10_000; i++)
    {
        benchmarks.RunScenario(scenario);
    }

    Console.WriteLine($"Profiling {scenario} for {seconds}s on {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
    var stopwatch = Stopwatch.StartNew();
    long operations = 0;
    while (stopwatch.Elapsed.TotalSeconds < seconds)
    {
        for (var i = 0; i < 256; i++)
        {
            benchmarks.RunScenario(scenario);
        }
        operations += 256;
    }
    Console.WriteLine($"{operations:N0} operations in {stopwatch.Elapsed.TotalSeconds:F3}s");
}
else
{
    BenchmarkSwitcher.FromAssembly(typeof(ValidationBenchmarks).Assembly).Run(args);
}
