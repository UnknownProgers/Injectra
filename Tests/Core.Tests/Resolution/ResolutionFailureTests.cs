using Xunit;

namespace Injectra.Core.Tests.Resolution;

public sealed class ResolutionFailureTests
{
	[Fact]
	public void MessageOnlyConstructorsKeepTheirOriginalContract()
	{
		var registration = new RegistrationException("registration");
		var resolution = new ResolutionException("resolution");
		Assert.Equal("registration", registration.Message);
		Assert.Equal("resolution", resolution.Message);
		Assert.Equal(FailureReason.Unknown, registration.Reason);
		Assert.Equal(FailureReason.Unknown, resolution.Reason);
		Assert.Empty(registration.DependencyPath);
		Assert.Empty(resolution.DependencyPath);
		Assert.Null(registration.ServiceType);
		Assert.Null(resolution.ServiceType);
	}

	[Fact]
	public void NestedMissingContractKeepsPathAfterResolutionUnwinds()
	{
		var builder = new ContainerBuilder("Level");
		builder.Register<Consumer>(r => new Consumer(r.Resolve<IService>()), Lifetime.Transient);
		using var container = builder.Build();
		var error = Assert.Throws<ResolutionException>(() => container.Resolve<Consumer>());
		Assert.Equal(FailureReason.ServiceNotRegistered, error.Reason);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Null(error.ImplementationType);
		Assert.Equal("Level", error.ContainerName);
		Assert.Equal("Service is not registered: Consumer -> IService.", error.Message);
		Assert.Equal([typeof(Consumer), typeof(IService)], error.DependencyPath);
		Assert.Throws<NotSupportedException>(() => ((IList<Type>)error.DependencyPath)[0] = typeof(object));
	}

	[Fact]
	public void AmbiguousContractHasNoSingleImplementation()
	{
		var builder = new ContainerBuilder();
		builder.RegisterInstance<IService>(new Service());
		builder.RegisterInstance<IService>(new Service());
		using var container = builder.Build();
		var error = Assert.Throws<ResolutionException>(() => container.TryResolve<IService>(out _));
		Assert.Equal(FailureReason.AmbiguousRegistration, error.Reason);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Null(error.ImplementationType);
		Assert.Equal([typeof(IService)], error.DependencyPath);
	}

	[Fact]
	public void RuntimeCycleSeparatesRequestedAliasFromImplementation()
	{
		var builder = new ContainerBuilder();
		builder.Register<Service>(r => (Service)r.Resolve<IService>(), Lifetime.Transient).As<IService>().AsSelf();
		using var container = builder.Build();
		var error = Assert.Throws<ResolutionException>(() => container.Resolve<Service>());
		Assert.Equal(FailureReason.CircularDependency, error.Reason);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Equal(typeof(Service), error.ImplementationType);
		Assert.Equal([typeof(Service), typeof(Service)], error.DependencyPath);
	}

	[Fact]
	public void NullFactoryReportsDependencyContractInRequestingChild()
	{
		var builder = new ContainerBuilder("Root");
		builder.Register<Service>(_ => null!, Lifetime.Transient).As<IService>();
		builder.Register<Consumer>(Lifetime.Transient);
		using var root = builder.Build();
		using var child = root.CreateChild(name: "Child");
		var error = Assert.Throws<ResolutionException>(() => child.Resolve<Consumer>());
		Assert.Equal(FailureReason.FactoryReturnedNull, error.Reason);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Equal(typeof(Service), error.ImplementationType);
		Assert.Equal("Child", error.ContainerName);
		Assert.Equal([typeof(Consumer), typeof(Service)], error.DependencyPath);
	}

	[Fact]
	public void InvalidGenericClosurePreservesOriginalException()
	{
		var builder = new ContainerBuilder("Root");
		builder.Register(typeof(Repository<>), Lifetime.Singleton).As(typeof(IRepository<>));
		using var container = builder.Build();
		var error = Assert.Throws<ResolutionException>(() => container.Resolve<IRepository<string>>());
		Assert.Equal(FailureReason.GenericConstraintViolation, error.Reason);
		Assert.IsAssignableFrom<ArgumentException>(error.InnerException);
		Assert.Equal(typeof(IRepository<string>), error.ServiceType);
		Assert.Equal(typeof(Repository<>), error.ImplementationType);
		Assert.Equal("Root", error.ContainerName);
	}

	[Fact]
	public void GenericFailureDuringBuildIncludesTheConsumer()
	{
		var builder = new ContainerBuilder("Level");
		builder.Register(typeof(Repository<>), Lifetime.Singleton).As(typeof(IRepository<>));
		builder.Register<RepositoryConsumer>(Lifetime.Transient);
		var error = Assert.Throws<ResolutionException>(() => builder.Build());
		Assert.Equal(FailureReason.GenericConstraintViolation, error.Reason);
		Assert.Equal([typeof(RepositoryConsumer), typeof(IRepository<string>)], error.DependencyPath);
	}

	[Fact]
	public void OpenContractIsRejectedByEveryRuntimeTypeOverload()
	{
		using var container = new ContainerBuilder().Build();
		var open = typeof(IRepository<>);
		var errors = new[]
		{
			Assert.Throws<ResolutionException>(() => container.Resolve(open)),
			Assert.Throws<ResolutionException>(() => container.ResolveAll(open)),
			Assert.Throws<ResolutionException>(() => container.TryResolve(open, out _))
		};
		Assert.All(errors, error =>
		{
			Assert.Equal(FailureReason.OpenGenericResolution, error.Reason);
			Assert.Equal(open, error.ServiceType);
		});
	}

	public interface IService;
	public sealed class Service : IService;
	public sealed class Consumer(IService service)
	{
		public IService Service { get; } = service;
	}
	public interface IRepository<T>;
	public sealed class RepositoryConsumer(IRepository<string> repository)
	{
		public IRepository<string> Repository { get; } = repository;
	}
	public sealed class Repository<T> : IRepository<T> where T : struct;
}
