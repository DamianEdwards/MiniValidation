# Validation performance investigation

This investigation addresses the string-allocation and loop opportunities in issues #39 and #40. It prioritizes successful validation, then shallow objects with few errors, then deeper and error-heavy graphs.

**Result:** existing APIs validate the measured valid fixtures with substantially less allocation and work. With normal runtime tiering/PGO, the four measured valid scenarios are **19-32% faster and allocate 32-55% fewer bytes** on both target frameworks. Error-path allocation also falls, but not every error-heavy or asynchronous scenario has a clear timing improvement.

All implementation, benchmark, regression-test, and report changes are consolidated on `damianedwards-validation-performance`. No public API or target-framework changes were made. There are no additional-API, breaking-change, or .NET 11-only optimization proposals: all reported gains use the existing APIs on both TFMs.

## Revisions and measurement scope

- Original library: `ab80129a0f77d0f0994db3d057a785e7d37770dd`.
- Final measured implementation: `a745e883adcc8cf4497123dda3186e331e5b3252`.
- The baseline and final binaries use the same new benchmark harness. The original binaries were preserved before library edits; the original-source/current-harness archive recipe below was also independently rebuilt and smoke-tested on both TFMs.
- BenchmarkDotNet 0.15.8, SDK 11.0.101, runtimes .NET 10.0.16 and .NET 11.0.1, x64 RyuJIT, workstation GC.
- Windows 11 10.0.26300.10191, Intel Core Ultra X9 388H, 16 logical cores. This was a shared, non-isolated Windows environment.

These are **warm-cache validation costs**, not model construction, metadata discovery, startup, or JSON serialization costs. Fixtures are reused; setup validates their expected results and representative error keys/counts. Time is elapsed nanoseconds per operation; allocation is managed bytes per operation. Synchronous fixtures are CPU-bound, but elapsed-time reductions are not measurements of whole-process CPU utilization. `AsyncYielding` also includes scheduler latency.

Two series are deliberately kept separate:

1. **Default runtime confirmation:** tiered compilation/PGO enabled, eight warmups and eight measured iterations, 200 ms per iteration, six priority cases per TFM.
2. **Complete controlled matrix:** `DOTNET_TieredCompilation=0`, three warmups and twelve measured iterations, 200 ms per iteration, all 23 cases per TFM. This removes tier-promotion differences from the broad comparison.

Both use one in-process launch per case, no explicit affinity, and BenchmarkDotNet's normal overhead evaluation/outlier handling. The CSVs retain the actual job settings. BenchmarkDotNet's out-of-process .NET 11 job failed with `GetRuntimeVersion not implemented for NotRecognized`, so both TFMs use the same in-process toolchain. An earlier affinity-constrained/tiered series showed tier-promotion artifacts and was discarded, not mixed into these results.

`*` below means the before/after **99.9% confidence intervals overlap**. Such timing differences should not be treated as established wins. Non-overlap is useful evidence, not a guarantee across machines or workloads. There were no alternating multi-launch trials; frequency changes, thermal behavior, scheduler activity, and shared-machine noise remain limitations. The exact means, interval margins, and overlap flags are preserved in [comparison.csv](performance/comparison.csv) and [tiered-comparison.csv](performance/tiered-comparison.csv).

## Priority scenarios with default runtime settings

### .NET 10

| Scenario | Before ns/op | After ns/op | Time reduction | Before B/op | After B/op |
|---|---:|---:|---:|---:|---:|
| ValidRequired | 118.16 | 85.81 | 27.4% | 696 | 472 |
| InvalidRequired | 294.19 | 239.25 | 18.7% * | 1232 | 1056 |
| ShallowValid | 235.33 | 165.49 | 29.7% | 1016 | 520 |
| ShallowOneError | 389.95 | 383.46 | 1.7% * | 1552 | 1104 |
| GraphValid | 3179.01 | 2559.76 | 19.5% | 11840 | 5280 |
| ArrayValid | 4814.42 | 3580.38 | 25.6% | 14576 | 6584 |

### .NET 11

| Scenario | Before ns/op | After ns/op | Time reduction | Before B/op | After B/op |
|---|---:|---:|---:|---:|---:|
| ValidRequired | 124.27 | 87.79 | 29.4% | 696 | 472 |
| InvalidRequired | 266.66 | 252.23 | 5.4% * | 1232 | 1056 |
| ShallowValid | 256.11 | 174.37 | 31.9% | 1016 | 520 |
| ShallowOneError | 400.27 | 342.68 | 14.4% | 1552 | 1104 |
| GraphValid | 3544.47 | 2611.47 | 26.3% | 11840 | 5280 |
| ArrayValid | 5046.29 | 3722.37 | 26.2% | 14576 | 6584 |

The low-water allocation costs are now 472 B for a valid `[Required]` object and 520 B for the three-property valid object. Validating a type with nothing to validate allocates **0 B** in the complete matrix below. This does **not** make annotated validation allocation-free: contexts, cycle tracking, and the independently mutable empty result still have costs.

On failure, the shallow default-runtime allocation drops from 1552 B to 1104 B (28.9%), although .NET 10's timing comparison is inconclusive. The single-required-error comparison likewise reduces allocation by 14.3% without establishing a default-runtime timing win on either TFM.

## Changes shipped

| Change | Mechanism and scope |
|---|---|
| Cache root facts and validation requirements | Cache interface/enumerable flags and independent shallow/recursive `RequiresValidation` answers per metadata-cache state. Compute member validation/async/recursion flags once. Metadata refresh invalidates the root answers alongside existing metadata. This removes repeated type checks, member scans, and capturing predicates from warm entry paths. |
| Iterate synchronous attribute arrays directly | Call `ValidationAttribute.GetValidationResult` through array loops rather than the general-purpose framework enumeration/error-wrapper path. The first required attribute executes first and short-circuits on failure; remaining attributes retain their order, including additional distinct required-attribute subclasses. The existing .NET 11 async-attribute framework path remains. |
| Render error paths only on failure | Carry member/index segments in a private value-type prefix. Share private ancestor nodes within one call and render/cache strings only when errors need them. Valid leaves allocate no path node and valid traversals do not build error-path strings. |
| Defer error storage and contexts | Allocate the working error map and synchronous attribute-result list only when needed. Create contexts only for stages that consume them, preserving context identity/sharing between stages and isolation between objects. Return a fresh mutable empty result where the original API did. |
| Replace pending-member dictionaries with bounded lists | The staged traversal needs ordered pending members, not hashed lookups. A list removes record hashing/dictionary entries while preserving getter and recursion order. Its initial capacity is capped at four and bounded by available members, reducing narrow-node buffers without adding growth for wider nodes relative to the intermediate four-slot list. |
| Streamline error accumulation | Use a single `TryGetValue` per key, render the prefix once per result, and remove an unreachable duplicate-key merge during final mapping. Message/key order and merging behavior remain covered by regressions. |
| Remove repeated discovery inside loops | Compute the declared element-type decision once per enumerable traversal; replace relevant LINQ predicates with explicit loops/metadata flags. |
| Cache constructed DI service types | Cache the `IValidate<T>`, `IAsyncValidate<T>`, and `IEnumerable<T>` constructed `Type` objects. Do not cache service-provider answers or validator instances; provider resolution, lifetimes, and activation behavior are retained. |

The aggregate before/after tables measure the **combined implementation**, not independent attribution of every change. The two narrower allocation experiments below isolate the final refinements. Cached metadata/service types trade one-time retained state per encountered type for less warm-call work; these benchmarks do not establish cold-start or total resident-memory improvements.

Two child sessions implemented metadata/root fast paths and lazy traversal/error paths in parallel; their commits were integrated with the parent attribute/scratch-buffer work onto the single branch.

### Refinement experiments and trade-offs

After the first integration, deferring the synchronous attribute scratch list changed the following .NET 11 allocations:

| Scenario | Before scratch refinement B/op | After scratch refinement B/op |
|---|---:|---:|
| ValidRequired | 496 | 472 |
| GraphValid, before capacity refinement | 5784 | 5760 |
| ShallowOneError | 1096 | 1104 |
| AsyncCompleted | 592 | 600 |

This is an intentional internal trade-off: successful synchronous calls avoid the list, but the added state reference costs 8 B on these error/callback paths compared with that intermediate implementation. Both remain substantially below the original library's allocations. Required/graph/completed-async timings in this scratch experiment were overlapping/noisy; the allocation saving, not an isolated CPU claim, justified it. See [scratch before](performance/scratch-ablation-net11.0.csv) and [scratch after](performance/scratch-after-net11.0.csv).

Profiles then identified pending-member arrays as a remaining large graph allocation. Bounding their initial capacity produced:

| Scenario | Four-slot list B/op | Bounded list B/op |
|---|---:|---:|
| GraphValid | 5760 | 5280 |
| ShallowGraphValid | 728 | 696 |
| ArrayValid | 6584 | 6584 |

The focused .NET 11 run measured GraphValid at 3232.3 +/- 68.1 ns and ShallowGraphValid at 364.3 +/- 14.8 ns after this refinement, versus the intermediate 3453.5 ns and 401.0 ns. The complete final rerun below is authoritative for the overall comparison; do not substitute the faster focused timings for it. ArrayValid's focused timing intervals overlapped. See [capacity experiment](performance/capacity-ablation-net11.0.csv); its before values are in the scratch-after export.

## Complete controlled matrix

All times are ns/op, both sides have tiered compilation disabled, and positive percentages mean less elapsed time. Do not mix these means or allocations with the default-runtime series: JIT optimization changes baseline enumeration/closure costs.

### .NET 10

| Scenario | Before ns/op | After ns/op | Time reduction | Before B/op | After B/op |
|---|---:|---:|---:|---:|---:|
| NothingToValidate | 33.81 | 10.70 | 68.4% | 96 | 0 |
| ValidRequired | 272.61 | 148.36 | 45.6% | 760 | 472 |
| InvalidRequired | 573.43 | 461.03 | 19.6% | 1336 | 1056 |
| ShallowValid | 654.62 | 311.47 | 52.4% | 1080 | 520 |
| ShallowOneError | 968.08 | 616.85 | 36.3% | 1656 | 1104 |
| GraphValid | 5867.48 | 3574.41 | 39.1% | 11904 | 5280 |
| GraphOneError | 6369.39 | 5400.42 | 15.2% | 12696 | 7824 |
| ShallowGraphValid | 686.88 | 390.79 | 43.1% | 1328 | 696 |
| ShallowGraphOneError | 1102.96 | 802.79 | 27.2% | 1952 | 1368 |
| GraphManyErrors | 11901.07 | 11694.27 | 1.7% * | 20936 | 16128 |
| ArrayValid | 10404.05 | 6349.89 | 39.0% | 14576 | 6584 |
| ArrayOneError | 10354.36 | 8028.81 | 22.5% | 15192 | 7272 |
| ArrayManyErrors | 25432.51 | 24467.86 | 3.8% * | 31825 | 20929 |
| ListValid | 9910.65 | 7833.69 | 21.0% | 14584 | 6592 |
| ListOneError | 10461.61 | 8844.38 | 15.5% | 15200 | 7280 |
| ValidWithEmptyProvider | 2027.87 | 1528.51 | 24.6% | 2330 | 1193 |
| ValidWithExternalValidator | 2264.38 | 1655.04 | 26.9% | 2731 | 1593 |
| InvalidWithExternalValidator | 2662.72 | 2389.24 | 10.3% * | 3307 | 2178 |
| GraphJsonValid | 6412.27 | 5138.34 | 19.9% | 11904 | 5280 |
| GraphJsonOneError | 6627.54 | 5785.42 | 12.7% | 12696 | 7824 |
| GraphDeclaredValid | 6211.34 | 3681.00 | 40.7% | 13824 | 7200 |
| AsyncCompleted | 201.43 | 160.51 | 20.3% | 776 | 600 |
| AsyncYielding | 1474.15 | 1474.42 | 0.0% slower * | 1407 | 1223 |

### .NET 11

| Scenario | Before ns/op | After ns/op | Time reduction | Before B/op | After B/op |
|---|---:|---:|---:|---:|---:|
| NothingToValidate | 32.14 | 9.35 | 70.9% | 88 | 0 |
| ValidRequired | 248.36 | 137.98 | 44.4% | 752 | 472 |
| InvalidRequired | 588.40 | 435.88 | 25.9% | 1328 | 1056 |
| ShallowValid | 727.08 | 285.67 | 60.7% | 1072 | 520 |
| ShallowOneError | 885.40 | 585.17 | 33.9% | 1648 | 1104 |
| GraphValid | 5184.63 | 3422.91 | 34.0% | 11896 | 5280 |
| GraphOneError | 5618.50 | 4101.75 | 27.0% | 12688 | 7824 |
| ShallowGraphValid | 634.30 | 401.59 | 36.7% | 1320 | 696 |
| ShallowGraphOneError | 936.25 | 806.13 | 13.9% | 1944 | 1368 |
| GraphManyErrors | 10981.92 | 8570.61 | 22.0% | 20928 | 16128 |
| ArrayValid | 8314.68 | 5807.64 | 30.2% | 14576 | 6584 |
| ArrayOneError | 8958.45 | 6272.58 | 30.0% | 15192 | 7272 |
| ArrayManyErrors | 19449.05 | 15404.35 | 20.8% | 31825 | 20929 |
| ListValid | 8601.74 | 5833.10 | 32.2% | 14584 | 6592 |
| ListOneError | 8791.10 | 6325.03 | 28.1% | 15200 | 7280 |
| ValidWithEmptyProvider | 2128.18 | 1036.75 | 51.3% | 2290 | 1185 |
| ValidWithExternalValidator | 2301.18 | 1155.20 | 49.8% | 2682 | 1577 |
| InvalidWithExternalValidator | 2706.45 | 1602.04 | 40.8% | 3259 | 2162 |
| GraphJsonValid | 5380.67 | 3555.63 | 33.9% | 11896 | 5280 |
| GraphJsonOneError | 5985.29 | 4420.68 | 26.1% | 12688 | 7824 |
| GraphDeclaredValid | 5424.51 | 3577.91 | 34.0% | 13576 | 6960 |
| AsyncCompleted | 177.26 | 151.83 | 14.3% | 776 | 600 |
| AsyncYielding | 1640.69 | 1566.00 | 4.6% * | 1408 | 1224 |

The dense-error .NET 10 graph/array cases do not establish a timing gain, although they allocate 23.0% and 34.2% less respectively. Yielding async validation likewise has no established timing gain on either TFM, despite lower allocation. These are not uniformly faster-path claims.

### Fixture definitions

The source of truth is [ValidationBenchmarks.cs](../tests/MiniValidation.Benchmarks/ValidationBenchmarks.cs):

- `NothingToValidate`: an unannotated object.
- `ValidRequired`/`InvalidRequired`: one required string, recursion disabled.
- `Shallow*`: three properties, with Required/StringLength/Range/Required attributes; zero or one error.
- `Graph*`: a 16-node chain with one required string per node; zero errors, one at the deepest node, or 16 errors.
- `ShallowGraph*`: two nodes, zero or one error.
- `Array*`/`List*`: 32 annotated elements, zero errors or one at the final element; `ArrayManyErrors` has 32 errors.
- `*Provider`/`*ExternalValidator`: an empty DI provider or a singleton no-error external validator on the required-string fixture. The invalid case still uses the required failure.
- `GraphJson*`: graph validation with camel-case error names; no serialization is measured.
- `GraphDeclaredValid`: valid graph with polymorphic traversal disabled.
- `Async*`: no-error `IAsyncValidatableObject` callbacks, synchronously completing or yielding once. These do not benchmark .NET 11 asynchronous validation attributes.

## CPU and allocation profiles

Collected original/final .NET 11 traces for `ValidRequired` and `GraphValid` with `dotnet-trace` 10.0.750501, using sampled thread-time plus verbose GC allocation events. Each driver ran for 12 seconds after fixture setup and 10,000 warmup operations. `pvanalyze` 0.0.1 analyzed the 2-10 second window to exclude setup.

| Profile | Before | After |
|---|---|---|
| ValidRequired CPU stacks | Repeated requirement discovery, framework `Validator.GetValidationErrors`, and array-enumerator frames accompany traversal/context costs. | Discovery/framework enumeration frames disappear from the reported hotspots. Cycle-tracking dictionary initialization and `ValidationContext` construction remain material. |
| GraphValid CPU stacks | `String.Concat`, traversal, and dictionary hashing/resizing appear prominently. | Error-prefix concatenation and pending-member dictionary work are removed. Cycle-tracking dictionary resize/initialization and traversal remain. |
| GraphValid allocation samples | `System.String`: 4,733,725,520 of 15,887,033,008 weighted sampled bytes, **29.8%**. | No `System.String` allocation samples in the analyzed window. Total per-operation allocation independently falls from 11896 B to 5280 B in the controlled BDN run. |

The graph's remaining sampled allocations include `ValidationContext`, its object-keyed dictionary, pending-member list storage, private path nodes, and cycle-tracking storage. Their presence drove the bounded-list refinement rather than another speculative loop rewrite.

[profile-allocations.csv](performance/profile-allocations.csv) contains all reported allocation types, sample ticks, weighted byte estimates, and shares for these four analyzed windows. [profile-cpu.csv](performance/profile-cpu.csv) retains the first 20 managed-frame entries from each CPU analysis with their exclusive sample-weight percentages.

**Interpretation limits:** allocation tick counts are not object counts, weighted sampled bytes are not exact allocations, and raw totals cannot be compared as per-operation savings because throughput differs. Absence of string samples alone is not proof of zero strings. The sampled-thread-time analyzer includes waits/weighted samples; its `totalCpuTimeMs` can exceed wall time and is not reported here as actual CPU usage. CPU-frame percentages are likewise sample weights, not process utilization or directly comparable cycle counts. The benchmark measurements, source changes, and profiles are complementary evidence.

Binary traces and full analyzer JSON remain in this session's measurement artifacts; only compact, reviewable exports are checked into the repository.

## Compatibility and validation

The complete final suites pass **200 tests on .NET 10 and 216 on .NET 11**, versus 172/188 originally. The full solution Release build, including samples, succeeds with zero warnings/errors.

Regression coverage preserves exact legacy collection/index/dot keys, JSON names, merged error ordering, class-level errors, independent mutable empty results, callback context identity, cycles, async suspension, and overlapping async calls. Differential attribute tests compare execution order/results with the framework, including required subclasses. Metadata tests cover shallow/recursive and polymorphic/declared-only cache separation, suppression, refresh invalidation, and roots whose custom metadata provider throws. All 28 added cases per TFM were also run against the original implementation: the same 200/216 tests pass there, pinning existing behavior rather than introducing new semantics.

In particular:

- Metadata-free `RequiresValidation` short circuits for callback and recursive enumerable roots remain intact.
- Existing default-equality cycle tracking is unchanged; it is not replaced with reference equality.
- Null enumerable elements retain their existing index behavior.
- Member getters, staged validation, callbacks, external resolution, cancellation, and async fail-fast behavior keep their existing contracts.
- The no-validation shared read-only empty result is unchanged; annotated successful validation still returns its own mutable result.

No unmeasured API or breaking-change proposal is included. Remaining profile costs are observations, not promises of further achievable savings.

## Reproduction

From the repository root in PowerShell, use an allowed NuGet source. This environment used the `azure-default` feed URL below because `api.nuget.org` is blocked. Run baseline and final timings serially, without builds/tests/profilers competing with them.

### Build the original library with the current harness

Use fresh scratch paths; do not overwrite an existing reproduction directory.

```powershell
$baseline = Join-Path $PWD 'artifacts\performance-baseline'
$archive = Join-Path $PWD 'artifacts\performance-baseline.zip'
New-Item -ItemType Directory -Force $baseline | Out-Null
git archive --format=zip --output=$archive ab80129a0f77d0f0994db3d057a785e7d37770dd
Expand-Archive $archive $baseline
foreach ($name in @('Program.cs', 'ValidationBenchmarks.cs', 'MiniValidation.Benchmarks.csproj')) {
    Copy-Item "tests\MiniValidation.Benchmarks\$name" "$baseline\tests\MiniValidation.Benchmarks\$name" -Force
}
$feed = 'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'
dotnet restore "$baseline\tests\MiniValidation.Benchmarks" --source $feed -p:NuGetAudit=false
dotnet build "$baseline\tests\MiniValidation.Benchmarks" -c Release --no-restore
dotnet restore tests\MiniValidation.Benchmarks --source $feed -p:NuGetAudit=false
dotnet build tests\MiniValidation.Benchmarks -c Release --no-restore
```

### Benchmark both TFMs

```powershell
$env:DOTNET_TieredCompilation = '0'
foreach ($tfm in @('net10.0', 'net11.0')) {
    $before = "$baseline\tests\MiniValidation.Benchmarks\bin\Release\$tfm\MiniValidation.Benchmarks.dll"
    $after = "tests\MiniValidation.Benchmarks\bin\Release\$tfm\MiniValidation.Benchmarks.dll"
    dotnet $before --filter '*' --inProcess --job short --warmupCount 3 --iterationCount 12 --iterationTime 200 --exporters JSON --artifacts "artifacts\baseline-$tfm"
    dotnet $after --filter '*' --inProcess --job short --warmupCount 3 --iterationCount 12 --iterationTime 200 --exporters JSON --artifacts "artifacts\after-$tfm"
}
Remove-Item Env:\DOTNET_TieredCompilation
$filters = @('*.ValidRequired', '*.InvalidRequired', '*.ShallowValid', '*.ShallowOneError', '*.GraphValid', '*.ArrayValid')
foreach ($tfm in @('net10.0', 'net11.0')) {
    $before = "$baseline\tests\MiniValidation.Benchmarks\bin\Release\$tfm\MiniValidation.Benchmarks.dll"
    $after = "tests\MiniValidation.Benchmarks\bin\Release\$tfm\MiniValidation.Benchmarks.dll"
    dotnet $before --filter $filters --inProcess --job short --warmupCount 8 --iterationCount 8 --iterationTime 200 --exporters JSON --artifacts "artifacts\tiered-baseline-$tfm"
    dotnet $after --filter $filters --inProcess --job short --warmupCount 8 --iterationCount 8 --iterationTime 200 --exporters JSON --artifacts "artifacts\tiered-after-$tfm"
}
```

### Capture and analyze profiles

Install the stated tool versions if not already available. `$before` and `$after` should point to the respective .NET 11 binaries.

```powershell
$env:DOTNET_TieredCompilation = '0'
$before = "$baseline\tests\MiniValidation.Benchmarks\bin\Release\net11.0\MiniValidation.Benchmarks.dll"
$after = 'tests\MiniValidation.Benchmarks\bin\Release\net11.0\MiniValidation.Benchmarks.dll'
foreach ($stage in @('baseline', 'final')) {
    $binary = if ($stage -eq 'baseline') { $before } else { $after }
    foreach ($scenario in @('ValidRequired', 'GraphValid')) {
        $trace = "artifacts\$stage-$scenario.nettrace"
        dotnet-trace collect --profile dotnet-sampled-thread-time,gc-verbose --output $trace --show-child-io -- dotnet $binary --profile $scenario 12
        pvanalyze cpustacks $trace --from 2000 --to 10000 --format Json --output "artifacts\$stage-$scenario-cpu.json"
        pvanalyze alloc $trace --from 2000 --to 10000 --format json > "artifacts\$stage-$scenario-alloc.json"
    }
}
Remove-Item Env:\DOTNET_TieredCompilation
```

### Evidence inventory

The [performance directory](performance/) contains original BenchmarkDotNet CSV exports for both controlled and default-runtime series, exact before/after comparison CSVs with confidence margins, the two refinement experiments, and compact CPU/allocation profile exports. Full harness source and regression tests are included on the same branch. The measured implementation revision above excludes only subsequent regression-test/report additions.
