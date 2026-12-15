using Xunit;

namespace Injectra.Core.Tests.Resolution;

public sealed class IsRegisteredTests
{
	[Fact]
	public void ChecksVisibleContractsWithoutActivatingAmbiguousFactories()
	{
		var calls = 0;
		var builder = new ContainerBuilder();
		for (var i = 0; i < 2; i++)
			builder.Register<Service>(_ =>
			{
				calls++;
				return new Service();
			}, Lifetime.Singleton).As<IService>();

		using var root = builder.Build();
		using var child = root.CreateChild();
		IResolver resolver = child;
		Assert.True(resolver.IsRegistered<IResolver>());
		Assert.True(resolver.IsRegistered(typeof(IService)));
		Assert.True(root.IsRegistered<IService>());
		Assert.False(resolver.IsRegistered<Service>());
		Assert.Equal(0, calls);
		Assert.All(root.GetDiagnostics().Registrations, entry => Assert.False(entry.IsCreated));
	}

	[Fact]
	public void CheckingAnInheritedTransientDoesNotPrepareItsInvalidChildGraph()
	{
		var builder = new ContainerBuilder();
		builder.Register<Service>(Lifetime.Singleton).As<IService>();
		builder.Register<Consumer>(Lifetime.Transient);
		using var root = builder.Build();
		using var child = root.CreateChild(b =>
		{
			b.RegisterInstance<IService>(new Service());
			b.RegisterInstance<IService>(new Service());
		});

		Assert.True(child.IsRegistered<Consumer>());
		Assert.Throws<RegistrationException>(() => child.Resolve<Consumer>());
		Assert.True(child.IsRegistered<Consumer>());
	}

	[Fact]
	public void OpenRegistrationMatchesClosedRequestsWithoutSpecializingOrCheckingConstraints()
	{
		var builder = new ContainerBuilder();
		builder.Register(typeof(Repository<>), Lifetime.Singleton).As(typeof(IRepository<>));
		using var root = builder.Build();
		using var child = root.CreateChild();
		Assert.True(child.IsRegistered(typeof(IRepository<>)));
		Assert.True(child.IsRegistered<IRepository<int>>());
		Assert.True(child.IsRegistered<IRepository<string>>());
		Assert.False(child.IsRegistered(typeof(Repository<>)));
		Assert.False(Assert.Single(root.GetDiagnostics().Registrations).IsSpecialization);
		Assert.Throws<ResolutionException>(() => child.Resolve<IRepository<string>>());
	}

	[Fact]
	public void ClosedLocalRegistrationDoesNotExposeOtherTypesOrLeakToParent()
	{
		using var root = new ContainerBuilder().Build();
		using var child = root.CreateChild(b => b.RegisterInstance<IRepository<int>>(new Repository<int>()));
		Assert.True(child.IsRegistered<IRepository<int>>());
		Assert.False(child.IsRegistered(typeof(IRepository<>)));
		Assert.False(child.IsRegistered<IRepository<long>>());
		Assert.False(root.IsRegistered<IRepository<int>>());
	}

	[Fact]
	public void InvalidQueriesAreRejected()
	{
		var container = new ContainerBuilder().Build();
		Assert.Throws<ArgumentNullException>(() => container.IsRegistered(null!));
		container.Dispose();
		Assert.Throws<ObjectDisposedException>(() => container.IsRegistered<IResolver>());
		Assert.Throws<ObjectDisposedException>(() => container.IsRegistered(typeof(IService)));
	}

	[Fact]
	public void WarmRegistrationChecksDoNotAllocate()
	{
		var builder = new ContainerBuilder();
		builder.Register(typeof(Repository<>), Lifetime.Singleton).As(typeof(IRepository<>));
		using var root = builder.Build();
		using var child = root.CreateChild();
		for (var i = 0; i < 1024; i++)
			Probe(child);
		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var i = 0; i < 1024; i++)
			Probe(child);
		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

		static void Probe(IResolver resolver)
		{
			resolver.IsRegistered<IRepository<int>>();
			resolver.IsRegistered(typeof(IService));
			resolver.IsRegistered<IResolver>();
		}
	}

	public interface IService;
	public sealed class Service : IService;
	public sealed class Consumer(IService service)
	{
		public IService Service { get; } = service;
	}
	public interface IRepository<T>;
	public sealed class Repository<T> : IRepository<T> where T : struct;
}
