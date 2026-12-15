<p align="center">
  <img src="icon.png" alt="Injectra logo" width="120"/>
</p>

<h1 align="center">Injectra</h1>

<p align="center">
  Lightweight, engine-independent dependency injection for games on .NET 10 LTS.
</p>

<p align="center">
  <a href="https://github.com/UnknownProgers/Injectra/releases">
    <img src="https://img.shields.io/github/v/release/UnknownProgers/Injectra?include_prereleases&amp;label=release" alt="GitHub Releases"/>
  </a>
  <a href="https://www.nuget.org/packages/Injectra/">
    <img src="https://img.shields.io/nuget/vpre/Injectra?label=NuGet" alt="Injectra on NuGet"/>
  </a>
</p>

Inspired by [VContainer](https://github.com/hadashiA/VContainer), [Zenject](https://github.com/modesttree/Zenject),
and [Microsoft.Extensions.DependencyInjection](https://github.com/dotnet/runtime/tree/main/src/libraries/Microsoft.Extensions.DependencyInjection).

Injectra prioritizes explicit registration, constructor injection, and predictable ownership.
One root container owns the application lifetime. Child containers define shorter lifetimes for levels,
matches, and other parts of the game. Optional lifecycle callbacks run when your game loop dispatches them.

Use containers on the main thread. The [Godot addon](https://github.com/UnknownProgers/Injectra.Godot) is available separately.

[Quick start](#quick-start) · [Lifetimes](#choose-a-lifetime) · [Levels](#give-each-level-a-child-container) ·
[Game loop](#connect-the-game-loop) · [Troubleshooting](#troubleshooting) · [Benchmarks](#benchmarks)

## Quick start

Create a .NET 10 console project. The command below targets the **0.9.1-alpha.1** preview once published.
Check [NuGet](https://www.nuget.org/packages/Injectra/) for available versions.

```sh
dotnet new console -n CoinGame -f net10.0
cd CoinGame
dotnet add package Injectra --version 0.9.1-alpha.1
```

Replace `Program.cs` with this complete example and run `dotnet run`.

```csharp
using Injectra;

var builder = new ContainerBuilder("Game");
builder.Register<ConsoleAudio>(Lifetime.Singleton).As<IAudio>();
builder.Register<Score>(Lifetime.Singleton);
builder.Register<Player>(Lifetime.Transient);

using var game = builder.Build();
var alice = game.Resolve<Player>();
var bob = game.Resolve<Player>();

alice.CollectCoin();
bob.CollectCoin();

public interface IAudio
{
	void PlayCoin();
}

public sealed class ConsoleAudio : IAudio
{
	public void PlayCoin() => Console.WriteLine("Ding!");
}

public sealed class Score
{
	public int Coins { get; private set; }

	public void AddCoin() => Coins++;
}

public sealed class Player(Score score, IAudio audio)
{
	public void CollectCoin()
	{
		score.AddCoin();
		audio.PlayCoin();
		Console.WriteLine($"Coins: {score.Coins}");
	}
}
```

You should see the shared score increase twice.

```text
Ding!
Coins: 1
Ding!
Coins: 2
```

`Register` describes how to create each object. `Build()` checks the local constructor graph.
Each `Resolve<Player>()` creates a player and supplies the same two singletons to its constructor.
The `using` declaration closes the game container at the end of the program.

## Choose a lifetime

| What you need | Registration | Who handles cleanup? |
| --- | --- | --- |
| One audio service shared by the game | `Register<ConsoleAudio>(Lifetime.Singleton)` | The declaring container |
| A fresh player on each request | `Register<Player>(Lifetime.Transient)` | The caller |
| An object created by the engine | `RegisterInstance(audio)` | The original owner |
| An existing object handed over to Injectra | `RegisterInstance(audio).OwnedByContainer()` | The declaring container |

A singleton is shared **per registration**. Registering the same class twice under different interfaces
can create two objects. To share one object through multiple contracts, chain the aliases on one registration.

By default, a registration exposes its concrete type. The first `.As<T>()` selects the contract callers can
request. Add `.AsSelf()` if you also need the concrete type. In the quick start, replace the audio registration with:

```csharp
builder.Register<ConsoleAudio>(Lifetime.Singleton)
	.As<IAudio>()
	.AsSelf();
```

Now `game.Resolve<IAudio>()` and `game.Resolve<ConsoleAudio>()` return the same object.
Use `.AsImplementedInterfaces()` to expose every implemented interface, including inherited ones.

Singletons are created on first use by default. Add `.NonLazy()` to a closed singleton registration
when startup must create it even if nobody requests it. Constructor dependencies are created first.
A service needed by Lifecycle can also be created during setup.

## Give each level a child container

In the quick start, the score belongs to the game. To reset it on each level, move the `Score` and `Player` registrations into
a child. Keep the four type declarations from the quick start and replace everything above them with:

```csharp
using Injectra;

var builder = new ContainerBuilder("Game");
builder.Register<ConsoleAudio>(Lifetime.Singleton).As<IAudio>();
using var game = builder.Build();

foreach (var name in new[] { "Forest", "Castle" })
{
	using var level = game.CreateChild(
		configure: local =>
		{
			local.Register<Score>(Lifetime.Singleton);
			local.Register<Player>(Lifetime.Transient);
		},
		name: name);

	Console.WriteLine(name);
	level.Resolve<Player>().CollectCoin();
	level.Resolve<Player>().CollectCoin();
}
```

Both levels print `Coins: 1` followed by `Coins: 2`. Leaving the loop body closes that level.
The next level starts with a fresh score and reuses the game's audio service.

```text
Game                    ConsoleAudio
├── Forest              Score, Player   (closed before Castle opens)
└── Castle              Score, Player
```

Why move `Player` too? The root checks its constructor registrations during `Build()`. A player registered
there would need a score visible from the root. The root cannot look down into a future level.

When a child requests a service, Injectra looks in the child first and then walks up the parent chain.

- A local registration replaces the entire inherited set for that contract.
- An inherited singleton uses the dependencies of its declaring container, even on first use from a child.
- An inherited transient uses the requesting child's overrides.

### Closing a level safely

Dispose a child when its level ends. Disposing the root also closes all remaining children.
Children close before their parent services. Within a container, owned `IDisposable` objects are
disposed in reverse acquisition order. Repeated disposal is safe.

**Keep an instance in one container chain.** Never register the same object independently in sibling
branches or separate roots. Register it once in the nearest common ancestor so both branches inherit it.
Injectra rejects a child's attempt to take ownership of an ancestor-managed instance. It cannot detect
every conflict across unrelated branches or roots.

If the engine already created an object, use `RegisterInstance`. A lazy singleton factory that returns
that object hides its identity until the first request. For example, a level could take ownership of an
audio device before the game's factory has ever run. Closing that level could leave the game with a disposed device.

Injectra calls `IDisposable.Dispose()` for owned services. It does not call `IAsyncDisposable.DisposeAsync()`.
If saving a game requires asynchronous work, await the save before closing the level. Arrange cleanup
explicitly for services that only support asynchronous disposal.

## Connect the game loop

Lifecycle is optional and ships in the same package. Use it when several services need startup or frame
callbacks. Your engine or game loop still decides when to run each frame.

Here is a separate, complete `Program.cs`. A level clock counts frames until its level closes.

```csharp
using Injectra;
using Injectra.Lifecycle;

var builder = new ContainerBuilder("Game");
builder.UseLifecycle();
using var game = builder.Build();
var loop = game.Resolve<InjectraLifecycle>();
loop.Initialize();

using (var level = game.CreateChild(local =>
	local.Register<LevelClock>(Lifetime.Singleton)
		.As<IInitializable>()
		.As<IFrameTickable>()))
{
	loop.Tick(0.5);
	loop.Tick(0.5);
}

loop.Tick(0.5); // The level has closed. Its clock receives no more ticks.

public sealed class LevelClock : IInitializable, IFrameTickable
{
	private int _frames;

	public void Initialize() => Console.WriteLine("Level started");

	public void FrameTick(double deltaTime) => Console.WriteLine($"Frame {++_frames}");
}
```

The output is `Level started`, `Frame 1`, then `Frame 2`. Call `UseLifecycle()` once on the root.
The manager is created during the build. Call `Initialize()` explicitly after building.

If your engine starts sending frames before startup finishes, check `loop.IsInitialized` before calling
`Tick` or `Dispatch`. It stays false until the initial participants finish successfully and returns to false
on disposal. It stays true during callbacks, so the usual rule against recursive dispatch still applies.

Only exposed contracts receive callbacks. A class that implements `IFrameTickable` must also expose it
through `.As<IFrameTickable>()` or `.AsImplementedInterfaces()`. Use singletons or existing instances.
The same object can join several phases, but only once per phase. Participant order is unspecified.

### When do callbacks start and stop?

| When you create a child | When its participants initialize |
| --- | --- |
| Before the root's `Initialize()` | During that call |
| After initialization, outside a callback | Before `CreateChild()` returns |
| Inside a callback | After the current traversal, before the enclosing lifecycle call returns |

Inside a callback, a new child's services are available immediately. Its first tick waits until the next
phase call, which may be in the same frame. A child created and closed in one traversal never joins.

Closing a child during a callback immediately stops callbacks throughout that subtree and disposes its
owned services. Finish work with those services first and return after closing the child. Close the root
from the game loop after callbacks finish. Recursive dispatch and disposing the manager during a callback
are unsupported.

### Prepare engine objects before initialization

If an engine object already exists, use a preparation callback to connect it to the new level.
For example, an existing HUD can display the level's score before any initializer runs.
In the level example, the equivalent setup with a console preview is:

```csharp
using var level = game.CreateChild(
	configure: local => local.Register<Score>(Lifetime.Singleton),
	prepare: ready => Console.WriteLine(ready.Resolve<Score>().Coins),
	name: "Forest");
```

Preparation runs synchronously after eager creation and before lifecycle attachment.
The root also accepts `builder.Build(prepare)`. If preparation throws, Injectra closes the failed branch.

### Add a custom phase

For a fixed physics step, define a contract, register a phase on the root, and dispatch it from the
engine's physics callback. This standalone example runs a single step.

```csharp
using Injectra;
using Injectra.Lifecycle;

var builder = new ContainerBuilder();
builder.UseLifecycle(phases => phases.RegisterPhase<IPhysicsStep, double>(
	static (body, seconds) => body.Step(seconds)));
builder.Register<Ball>(Lifetime.Singleton).As<IPhysicsStep>();

using var game = builder.Build();
var loop = game.Resolve<InjectraLifecycle>();
loop.Initialize();
loop.Dispatch<IPhysicsStep, double>(1.0 / 60);

public interface IPhysicsStep
{
	void Step(double seconds);
}

public sealed class Ball : IPhysicsStep
{
	public void Step(double seconds) => Console.WriteLine("Ball moved");
}
```

## Registration and lookup reference

### Which lookup should I use?

| Question | Call | If the contract is missing |
| --- | --- | --- |
| I need one player | `game.Resolve<Player>()` | Throws `ResolutionException` |
| Can I play a sound if audio is available? | `game.TryResolve<IAudio>(out var audio)` | Returns `false` |
| Is audio configured? | `game.IsRegistered<IAudio>()` | Returns `false` |
| Which audio outputs are available? | `game.ResolveAll<IAudio>()` | Returns an empty collection |

`TryResolve` creates the service if present. It still throws for ambiguity, broken dependencies, or
activation failures. `IsRegistered` checks visibility without invoking a factory, closing an open generic,
or checking uniqueness. A positive result alone cannot guarantee successful construction.

Multiple registrations can expose one interface. Use `ResolveAll` to get all local matches, or the
inherited set if none are local. Order is unspecified. A single request for an ambiguous contract fails.
Registering the same concrete contract twice is invalid.

The lookup methods also accept a runtime `Type`. Injectra supplies `IResolver` for the current container.
For custom implementations of `IResolver`, the default `TryResolve` uses `ResolveAll` and may activate
multiple services. Implement `IsRegistered(Type)` to support inspection or it throws `NotSupportedException`.

### Factories

Prefer constructor injection when the dependencies are known. Supply a factory when creation needs
custom logic. For example, replace the quick start's player registration with:

```csharp
builder.Register(resolver => new Player(
	resolver.Resolve<Score>(),
	resolver.Resolve<IAudio>()), Lifetime.Transient);
```

Factories run when an instance is needed. Injectra cannot inspect the dependencies inside a factory
during graph validation. Errors in that code can first appear at resolution time.

### Open generics

Register a family of services together when each type should have its own implementation.
This standalone example creates separate repositories for scores and names.

```csharp
using Injectra;

var builder = new ContainerBuilder();
builder.Register(typeof(Repository<>), Lifetime.Singleton).As(typeof(IRepository<>));
using var game = builder.Build();

var scores = game.Resolve<IRepository<int>>();
var names = game.Resolve<IRepository<string>>();

public interface IRepository<T>;
public sealed class Repository<T> : IRepository<T>;
```

Each closed implementation gets its own singleton. Generic parameters must match in number and order.
Request a closed type such as `IRepository<int>`. Its constraints and constructor graph are checked when
the closed registration is prepared. Open registrations cannot use `.NonLazy()`.

## Troubleshooting

### Why did the build fail?

`Build()` checks local registrations and their constructor dependencies before eager creation.
For example, remove the `Score` registration from the quick start and the builder reports
`Player -> Score`. To inspect that failure, replace the build and gameplay lines with:

```csharp
try
{
	using var game = builder.Build();
}
catch (RegistrationException error) when (error.Reason == FailureReason.ServiceNotRegistered)
{
	Console.WriteLine($"Missing {error.ServiceType?.Name} in {error.ContainerName}");
	Console.WriteLine(string.Join(" -> ", error.DependencyPath.Select(type => type.Name)));
}
```

Use `RegistrationException` for registration and graph errors, and `ResolutionException` for failed
lookups or activation requests. Both expose `Reason`, `ServiceType`, `ImplementationType`, `ContainerName`,
and `DependencyPath`. Types and names can be unknown. The path is a read-only local snapshot and can be
empty outside a traversal. Exceptions from your constructors and factories propagate unchanged.

After a validation failure you can correct a root builder and retry. For a failed child, call
`CreateChild()` again. Once eager creation starts, the builder is consumed even if creation fails.
Injectra disposes the failed container and combines activation and cleanup errors in an `AggregateException`.

### What is alive right now?

Add this line after the first coin pickup in the quick start.

```csharp
Console.WriteLine(game.GetDiagnostics());
```

The snapshot shows children, contracts, creation state, ownership, overrides, and constructor dependencies.
It does not create services or retain references to them. You can inspect it after disposal.
Factories hide their internal dependencies, and transient instances are never tracked.

Each root starts at ID 1. Children receive increasing IDs in creation order. IDs are stable across
snapshots and never reused within that root. Names are optional and can repeat. A child snapshot
includes its subtree and can refer to ancestors by ID. Compare snapshots from the same root only.

### What happens if a callback throws?

- A failed tick stops the current traversal. Pending child attachments are still processed. Later ticks are allowed.
- A failed initial traversal faults the manager and closes pending children. Rebuild the root to start again.
- A deferred child setup failure closes that child. An already initialized manager remains usable.
- Multiple errors are combined in `AggregateException`. Disposal errors surface synchronously from `Dispose()`.

### Compiler diagnostics

The NuGet package includes a Roslyn analyzer and a constructor generator. Supported registrations use
generated constructor calls automatically. Others use reflection. The analyzer follows a single fluent
chain, so runtime validation still matters.

| Code | What to check |
| --- | --- |
| INJ001 | Provide a public constructor or a factory. |
| INJ002 | Keep one public constructor or select one in a factory. |
| INJ003 | Register a concrete implementation for the interface or abstract class. |
| INJ004 | Informational. The generator explains why it uses reflection for this type. |
| INJ005 | Match the open generic argument count and order. |
| INJ006 | Use `.NonLazy()` only with singletons. |
| INJ007 | Remove a repeated contract from the registration chain. |
| INJ008 | Remove the explicit registration of the built-in `IResolver`. |

Configure individual rules in `.editorconfig`. Warning rules can fail a build with `TreatWarningsAsErrors`.

**Trimming and NativeAOT are unsupported.** Keep `PublishTrimmed` and `PublishAot` disabled.
Earlier Linux x64 tests on .NET 11 found failures with reflection and open generics under NativeAOT.
Generated constructors alone do not ensure compatibility.

## Benchmarks

[.NET 10 benchmark results](https://github.com/UnknownProgers/Injectra/blob/master/docs/benchmarks-net10.md)
compare Injectra, Grove, and Microsoft DI on container creation and service resolution.
The report includes timing, managed allocations, and the command to reproduce the measurements.

## License

[MIT license](https://github.com/UnknownProgers/Injectra/blob/master/LICENSE)
