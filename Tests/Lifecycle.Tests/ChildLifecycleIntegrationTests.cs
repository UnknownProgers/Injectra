using Xunit;
using static Injectra.Lifecycle.Tests.RootLifecycleIntegrationTests;

namespace Injectra.Lifecycle.Tests;

public sealed class ChildLifecycleIntegrationTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ChildrenJoinTheRootManagerAndInitializeOnce(bool initializeFirst)
	{
		var parentState = new State();
		var childState = new State();
		var builder = new ContainerBuilder().UseLifecycle();
		builder.Register<Session>(_ => new Session(parentState), Lifetime.Singleton).AsImplementedInterfaces();
		using var root = builder.Build();
		var lifecycle = root.Resolve<InjectraLifecycle>();
		if (initializeFirst) lifecycle.Initialize();
		using var child = root.CreateChild(b =>
			b.Register<Session>(_ => new Session(childState), Lifetime.Singleton).AsImplementedInterfaces());
		Assert.Same(lifecycle, child.Resolve<InjectraLifecycle>());
		Assert.Equal(initializeFirst ? 1 : 0, childState.Initializations);
		if (!initializeFirst) lifecycle.Initialize();
		using var empty = child.CreateChild();
		lifecycle.Tick(0.1);
		Assert.Equal(1, parentState.Initializations);
		Assert.Equal(1, childState.Initializations);
		Assert.Equal(1, parentState.Ticks);
		Assert.Equal(1, childState.Ticks);
		child.Dispose();
		lifecycle.Tick(0.1);
		Assert.Equal(2, parentState.Ticks);
		Assert.Equal(1, childState.Ticks);
		Assert.Equal(1, childState.Disposals);
	}

	[Fact]
	public void SparsePhasesTrackOnlyTheirOwnBranchesAcrossDisposalAndReattachment()
	{
		var builder = new ContainerBuilder().UseLifecycle(manager =>
			manager.RegisterPhase<IPhysics, double>(static (participant, dt) => participant.Physics(dt)));
		using var root = builder.Build();
		var lifecycle = root.Resolve<InjectraLifecycle>();
		var frame = new State();
		var physics = new State();
		using var empty = root.CreateChild();
		using var level = empty.CreateChild(b => b.RegisterInstance<IFrameTickable>(new FrameOnly(frame)));
		using var sibling = root.CreateChild(b => b.RegisterInstance<IPhysics>(new PhysicsOnly(physics)));
		lifecycle.Initialize();
		lifecycle.Tick(0.1);
		lifecycle.Dispatch<IPhysics, double>(0.02);
		Assert.Equal(1, frame.Ticks);
		Assert.Equal(1, physics.PhysicsCalls);

		empty.Dispose();
		lifecycle.Tick(0.1);
		lifecycle.Dispatch<IPhysics, double>(0.02);
		Assert.Equal(1, frame.Ticks);
		Assert.Equal(2, physics.PhysicsCalls);

		using var next = sibling.CreateChild(b => b.RegisterInstance<IFrameTickable>(new FrameOnly(frame)));
		lifecycle.Tick(0.1);
		Assert.Equal(2, frame.Ticks);
	}

	[Fact]
	public void DisposingLifecycleDetachesRootAndExistingChildrenWithoutClosingThem()
	{
		using var root = new ContainerBuilder().UseLifecycle().Build();
		using var child = root.CreateChild();
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		lifecycle.Dispose();

		var state = new State();
		void Register(ContainerBuilder builder) =>
			builder.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces();

		using var sibling = root.CreateChild(Register);
		using var grandchild = child.CreateChild(Register);
		Assert.Equal(0, state.Constructions);
		Assert.NotSame(sibling.Resolve<IInitializable>(), grandchild.Resolve<IInitializable>());
		Assert.Equal(2, state.Constructions);
		Assert.Equal(0, state.Initializations);
	}

	[Fact]
	public void GrandchildrenParticipateInCustomPhasesWithoutRepeatedSetup()
	{
		var state = new State();
		var builder = new ContainerBuilder().UseLifecycle(lifecycle =>
			lifecycle.RegisterPhase<IPhysics, double>(static (p, dt) => p.Physics(dt)));
		using var root = builder.Build();
		using var child = root.CreateChild();
		using var grandchild = child.CreateChild(b =>
			b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces());
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		lifecycle.Dispatch<IPhysics, double>(0.02);
		Assert.Equal(1, state.Initializations);
		Assert.Equal(1, state.PhysicsCalls);
		child.Dispose();
		lifecycle.Dispatch<IPhysics, double>(0.02);
		Assert.Equal(1, state.PhysicsCalls);
		Assert.Equal(1, state.Disposals);
	}

	[Fact]
	public void FailedChildInitializationCleansTheChildAndLeavesTheRootUsable()
	{
		var expected = new ApplicationException("child initialization");
		var state = new State { OnInitialize = () => throw expected };
		using var root = new ContainerBuilder().UseLifecycle().Build();
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		Assert.Same(expected, Assert.Throws<ApplicationException>(() => root.CreateChild(b =>
			b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces())));
		Assert.Equal(1, state.Disposals);
		lifecycle.Tick(0.1);
		Assert.Equal(0, state.Ticks);
		using var next = root.CreateChild();
	}

	[Fact]
	public void ChildTransientFailsBeforeCreation()
	{
		var state = new State();
		using var root = new ContainerBuilder().UseLifecycle().Build();
		var error = Assert.Throws<RegistrationException>(() => root.CreateChild(b =>
			b.Register<IFrameTickable>(_ => new Session(state), Lifetime.Transient), "Level"));
		Assert.Equal(FailureReason.InvalidLifetime, error.Reason);
		Assert.Equal(typeof(IFrameTickable), error.ServiceType);
		Assert.Equal("Level", error.ContainerName);
		Assert.Equal(0, state.Constructions);
	}

	[Fact]
	public void ParentInstanceCannotBeAttachedAgainThroughAChild()
	{
		var state = new State();
		var participant = new Session(state);
		var builder = new ContainerBuilder().UseLifecycle();
		builder.RegisterInstance<IFrameTickable>(participant);
		using var root = builder.Build();
		var error = Assert.Throws<RegistrationException>(() => root.CreateChild(b =>
			b.RegisterInstance<IFrameTickable>(participant), "Level"));
		Assert.Equal(FailureReason.DuplicateLifecycleParticipant, error.Reason);
		Assert.Equal(typeof(IFrameTickable), error.ServiceType);
		Assert.Equal(typeof(Session), error.ImplementationType);
		Assert.Equal("Level", error.ContainerName);
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Ticks);
		Assert.Equal(0, state.Disposals);
	}

	[Fact]
	public void FailedAttachmentReleasesOnlyTheNewParticipantsAcrossPhases()
	{
		var existing = new EqualTick();
		var state = new State();
		var candidate = new Session(state);
		var builder = new ContainerBuilder().UseLifecycle();
		builder.RegisterInstance<IFrameTickable>(existing);
		using var root = builder.Build();
		Assert.Throws<RegistrationException>(() => root.CreateChild(b =>
		{
			b.RegisterInstance(candidate).As<IInitializable>().As<IFrameTickable>();
			b.RegisterInstance<IFrameTickable>(existing);
		}));
		Assert.Throws<RegistrationException>(() => root.CreateChild(b => b.RegisterInstance<IFrameTickable>(existing)));

		using var child = root.CreateChild(b => b.RegisterInstance(candidate).As<IInitializable>().As<IFrameTickable>());
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Initializations);
		Assert.Equal(1, state.Ticks);
		Assert.Equal(1, existing.Ticks);
	}

	[Fact]
	public void FailedInitializationReleasesParticipantForImmediateRetry()
	{
		var state = new State { OnInitialize = () => throw new ApplicationException() };
		var participant = new Session(state);
		using var root = new ContainerBuilder().UseLifecycle().Build();
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		Assert.Throws<ApplicationException>(() => root.CreateChild(b => b.RegisterInstance(participant).AsImplementedInterfaces()));
		state.OnInitialize = null;
		using var child = root.CreateChild(b => b.RegisterInstance(participant).AsImplementedInterfaces());
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Ticks);
	}

	[Fact]
	public void ChildDisposalDuringDispatchIsSynchronousAndStopsFutureTicks()
	{
		var state = new State();
		using var root = new ContainerBuilder().UseLifecycle().Build();
		using var child = root.CreateChild(b =>
			b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces());
		state.OnTick = () =>
		{
			child.Dispose();
			child.Dispose();
			Assert.Equal(1, state.Disposals);
			Assert.Throws<ObjectDisposedException>(() => child.Resolve<IFrameTickable>());
			Assert.Throws<ObjectDisposedException>(() => child.CreateChild());
		};
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Ticks);
		Assert.Equal(1, state.Disposals);
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Ticks);
	}

	[Fact]
	public void ChildCreatedDuringTickJoinsAfterTheCurrentPhase()
	{
		var state = new State();
		var builder = new ContainerBuilder().UseLifecycle();
		var creator = new State();
		builder.Register<IFrameTickable>(_ => new Session(creator), Lifetime.Singleton);
		using var root = builder.Build();
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		creator.OnTick = () =>
		{
			creator.OnTick = null;
			var child = root.CreateChild(b =>
				b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces());
			Assert.Same(lifecycle, child.Resolve<InjectraLifecycle>());
			Assert.Equal(0, state.Initializations);
		};
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Initializations);
		Assert.Equal(0, state.Ticks);
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Ticks);
	}

	[Fact]
	public void ChildCreatedByAChildTickInitializesEvenWhenTheTickThrows()
	{
		var expected = new ApplicationException("tick");
		var creator = new State();
		var state = new State();
		using var root = new ContainerBuilder().UseLifecycle().Build();
		using var level = root.CreateChild(b =>
			b.Register<IFrameTickable>(_ => new Session(creator), Lifetime.Singleton));
		creator.OnTick = () =>
		{
			creator.OnTick = null;
			level.CreateChild(b =>
				b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces());
			throw expected;
		};
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		Assert.Same(expected, Assert.Throws<ApplicationException>(() => lifecycle.Tick(0.1)));
		Assert.Equal(1, state.Initializations);
		Assert.Equal(0, state.Ticks);
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Ticks);
	}

	[Fact]
	public void ChildClosedBeforeDeferredAttachmentIsSkipped()
	{
		var state = new State();
		var creator = new State();
		var builder = new ContainerBuilder().UseLifecycle();
		builder.Register<IFrameTickable>(_ => new Session(creator), Lifetime.Singleton);
		using var root = builder.Build();
		creator.OnTick = () =>
		{
			using var child = root.CreateChild(b =>
				b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces());
		};
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		lifecycle.Tick(0.1);
		Assert.Equal(0, state.Constructions);
		Assert.Equal(0, state.Initializations);
	}

	[Fact]
	public void DeferredFailureCleansChildAndPreservesTheTickError()
	{
		var tickError = new ApplicationException("tick");
		var initError = new ApplicationException("initialize");
		var state = new State { OnInitialize = () => throw initError };
		var creator = new State();
		var builder = new ContainerBuilder().UseLifecycle();
		builder.Register<IFrameTickable>(_ => new Session(creator), Lifetime.Singleton);
		using var root = builder.Build();
		creator.OnTick = () =>
		{
			creator.OnTick = null;
			root.CreateChild(b =>
				b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces());
			throw tickError;
		};
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		var error = Assert.Throws<AggregateException>(() => lifecycle.Tick(0.1));
		Assert.Contains(tickError, error.InnerExceptions);
		Assert.Contains(initError, error.InnerExceptions);
		Assert.Equal(1, state.Disposals);
		lifecycle.Tick(0.1);
		Assert.Equal(0, state.Ticks);
	}

	[Fact]
	public void ChildrenCreatedDuringInitializationAreInitializedBeforeTheFirstTick()
	{
		var creator = new State();
		var state = new State();
		var nested = new State();
		var builder = new ContainerBuilder().UseLifecycle();
		builder.Register<IInitializable>(_ => new Session(creator), Lifetime.Singleton);
		using var root = builder.Build();
		creator.OnInitialize = () => root.CreateChild(b =>
			b.Register<Session>(_ => new Session(state), Lifetime.Singleton).AsImplementedInterfaces());
		state.OnInitialize = () => root.CreateChild(b =>
			b.Register<Session>(_ => new Session(nested), Lifetime.Singleton).AsImplementedInterfaces());
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		Assert.Equal(1, state.Initializations);
		Assert.Equal(1, nested.Initializations);
		lifecycle.Tick(0.1);
		Assert.Equal(1, state.Ticks);
		Assert.Equal(1, nested.Ticks);
	}

	[Fact]
	public void EqualButDistinctParticipantsCanJoinDifferentContainers()
	{
		var first = new EqualTick();
		var second = new EqualTick();
		var builder = new ContainerBuilder().UseLifecycle();
		builder.RegisterInstance<IFrameTickable>(first);
		using var root = builder.Build();
		using var child = root.CreateChild(b => b.RegisterInstance<IFrameTickable>(second));
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		lifecycle.Tick(0.1);
		Assert.Equal(1, first.Ticks);
		Assert.Equal(1, second.Ticks);
	}

	private sealed class EqualTick : IFrameTickable
	{
		internal int Ticks;
		public void FrameTick(double deltaTime) => Ticks++;
		public override bool Equals(object? obj) => obj is EqualTick;
		public override int GetHashCode() => 0;
	}

	[Fact]
	public void WarmDispatchWithChildrenDoesNotAllocate()
	{
		using var root = new ContainerBuilder().UseLifecycle().Build();
		using var child = root.CreateChild(b =>
			b.Register<IFrameTickable>(_ => new Session(new State()), Lifetime.Singleton));
		var lifecycle = root.Resolve<InjectraLifecycle>();
		lifecycle.Initialize();
		for (var i = 0; i < 1024; i++) lifecycle.Tick(0.1);
		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var i = 0; i < 1024; i++) lifecycle.Tick(0.1);
		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
	}
}
