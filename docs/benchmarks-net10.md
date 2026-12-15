# Container benchmarks on .NET 10

Measured on December 15, 2026 with Injectra 0.9.0-alpha.1, GroveGames.DependencyInjection 0.8.1,
and Microsoft.Extensions.DependencyInjection 10.0.10.

## Mean time per operation

| Operation | Injectra | Grove | Microsoft DI |
| --- | ---: | ---: | ---: |
| Resolve a singleton | 3.770 ns | 5.658 ns | 3.675 ns |
| Resolve a transient with three singleton dependencies | 10.253 ns | 17.626 ns | 5.892 ns |
| Resolve a transient via a factory | 7.087 ns | 8.734 ns | 7.765 ns |
| Register four services and build the container | 329.430 ns | 782.731 ns | 670.346 ns |

## Managed memory allocated per operation

| Operation | Injectra | Grove | Microsoft DI |
| --- | ---: | ---: | ---: |
| Singleton | 0 B | 0 B | 0 B |
| Transient | 24 B | 24 B | 24 B |
| Factory | 24 B | 24 B | 24 B |
| Registration and build | 2248 B | 3344 B | 6240 B |

## What the tests measure

The [comparison code](../Benchmarks/Comparison/ContainerComparisonBenchmarks.cs) follows
[Grove's benchmark scenarios](https://github.com/grovegs/DependencyInjection/blob/9bac3d464f38057127b0c904545e5c056a415728/sandbox/DotnetBenchmark/ResolveBenchmark.cs).

- Resolution uses warmed containers and the runtime type APIs `Resolve(Type)` and `GetRequiredService(Type)`.
  The transient constructor accepts three dependencies and stores no fields. The factory creates an empty object.
- The build test registers three singletons and one transient. It excludes resolution and disposal.
  Microsoft DI uses its default provider options. Source generators are enabled where applicable.

## Reproduce the run

The test machine ran CachyOS Linux x64 on an AMD Ryzen 7 9800X3D with .NET SDK 10.0.116,
.NET runtime 10.0.16, and BenchmarkDotNet 0.16.0-preview.2. Run this command from the repository root.

`
This short run used one process launch per benchmark, three warmup iterations and five measurement
iterations targeting 100 ms each. BenchmarkDotNet flagged some iterations just below 100 ms.
Small timing differences can vary between runs. Measure your own service graph before drawing
conclusions about game performance.
