using Xunit;

namespace Injectra.Core.Tests.Resolution;

public sealed class TryResolveTests
{
	[Fact]
	public void MissingContractReturnsDefaultWithoutHidingInvalidRequests()
	{
		using var container = new ContainerBuilder().Build();
		Assert.False(container.TryResolve<IService>(out var missing));
		Assert.Null(missing);
		Assert.False(container.TryResolve<int>(out var value));
		Assert.Equal(0, value);
		Assert.False(container.TryResolve(typeof(IService), out var instance));
		Assert.Null(instance);
		Assert.Throws<ArgumentNullException>(() => container.TryResolve(null!, out _));
		Assert.Throws<ResolutionException>(() => container.TryResolve(typeof(Repository<>), out _));
		container.Dispose();
		Assert.Throws<ObjectDisposedException>(() => container.TryResolve<IService>(out _));
		Assert.Throws<ObjectDisposedException>(() => container.TryResolve(typeof(IService), out _));
	}

	[Fact]
	public void ChildUsesLocalOverridesAndInheritedLifetimes()
	{
		var builder = new ContainerBuilder();
		builder.RegisterInstance<IService>(new Service());
		builder.Register<Consumer>(Lifetime.Transient);
		builder.Register(typeof(Repository<>), Lifetime.Singleton).As(typeof(IRepository<>));
		using var root = builder.Build();
		var local = new Service();
		using var child = root.CreateChild(b => b.RegisterInstance<IService>(local));
		IResolver resolver = child;
		Assert.True(resolver.TryResolve<Consumer>(out var first));
		Assert.Same(local, first.Service);
		Assert.True(resolver.TryResolve(typeof(Consumer), out var second));
		Assert.NotSame(first, second);
		Assert.Same(local, Assert.IsType<Consumer>(second).Service);
		Assert.True(resolver.TryResolve<IResolver>(out var self));
		Assert.Same(child, self);
		Assert.True(resolver.TryResolve<IRepository<int>>(out var repository));
		Assert.Same(root.Resolve<IRepository<int>>(), repository);
		Assert.Throws<ResolutionException>(() => resolver.TryResolve(typeof(IRepository<string>), out _));
	}

	[Fact]
	public void AmbiguityIsRejectedBeforeEitherFactoryRuns()
	{
		var calls = 0;
		var builder = new ContainerBuilder();
		for (var i = 0; i < 2; i++)
			builder.Register<IService>(_ =>
			{
				calls++;
				return new Service();
			}, Lifetime.Transient);
		using var container = builder.Build();
		Assert.Throws<ResolutionException>(() => container.TryResolve<IService>(out _));
		Assert.Throws<ResolutionException>(() => container.TryResolve(typeof(IService), out _));
		Assert.Equal(0, calls);
	}

	[Fact]
	public void FactoryErrorsAndMissingNestedDependenciesPropagate()
	{
		var error = new ApplicationException();
		var builder = new ContainerBuilder();
		builder.Register<IService>(r => r.Resolve<Service>(), Lifetime.Transient);
		builder.Register<Consumer>(_ => throw error, Lifetime.Singleton);
		using var container = builder.Build();
		Assert.Throws<ResolutionException>(() => container.TryResolve<IService>(out _));
		Assert.Same(error, Assert.Throws<ApplicationException>(() => container.TryResolve(typeof(Consumer), out _)));
	}

	[Fact]
	public void WarmSingletonHitsAndMissingContractsDoNotAllocate()
	{
		var builder = new ContainerBuilder();
		builder.Register<Service>(Lifetime.Singleton);
		using var container = builder.Build();
		IResolver resolver = container;
		for (var i = 0; i < 1024; i++)
			Probe(resolver);
		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var i = 0; i < 1024; i++)
			Probe(resolver);
		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

		static void Probe(IResolver source)
		{
			source.TryResolve<Service>(out _);
			source.TryResolve(typeof(Service), out _);
			source.TryResolve<IService>(out _);
			source.TryResolve(typeof(IService), out _);
		}
	}

	[Fact]
	public void ExistingResolverImplementationsUseDefaultMethods()
	{
		var service = new Service();
		var builder = new ContainerBuilder();
		builder.RegisterInstance<IService>(service);
		using var container = builder.Build();
		IResolver resolver = new Forwarder(container);
		Assert.True(resolver.TryResolve<IService>(out var first));
		Assert.True(resolver.TryResolve(typeof(IService), out var second));
		Assert.Same(service, first);
		Assert.Same(service, second);
		Assert.False(resolver.TryResolve<Service>(out _));
	}

	[Fact]
	public void DefaultRegistrationChecksDoNotResolveThroughLegacyResolvers()
	{
		var calls = 0;
		var builder = new ContainerBuilder();
		builder.Register<Service>(_ =>
		{
			calls++;
			return new Service();
		}, Lifetime.Transient);
		using var container = builder.Build();
		IResolver resolver = new Forwarder(container);
		Assert.Throws<NotSupportedException>(() => resolver.IsRegistered<Service>());
		Assert.Throws<NotSupportedException>(() => resolver.IsRegistered(typeof(Service)));
		Assert.Equal(0, calls);
	}

	private sealed class Forwarder(IResolver source) : IResolver
	{
		public T Resolve<T>() => source.Resolve<T>();
		public object Resolve(Type serviceType) => source.Resolve(serviceType);
		public IReadOnlyList<T> ResolveAll<T>() => source.ResolveAll<T>();
		public IReadOnlyList<object> ResolveAll(Type serviceType) => source.ResolveAll(serviceType);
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
