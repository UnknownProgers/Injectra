using Xunit;

namespace Injectra.Core.Tests.Resolution;

public sealed class RegistrationFailureTests
{
	[Theory]
	[InlineData(typeof(Service), typeof(IDisposable), FailureReason.InvalidContract)]
	[InlineData(typeof(List<>), typeof(IDictionary<,>), FailureReason.InvalidGenericContract)]
	[InlineData(typeof(List<>), typeof(ISet<>), FailureReason.InvalidGenericContract)]
	public void InvalidAliasReportsBothTypesBeforeBuild(Type implementation, Type contract, FailureReason reason)
	{
		var registration = new ContainerBuilder("Root").Register(implementation, Lifetime.Singleton);
		var error = Assert.Throws<RegistrationException>(() => registration.As(contract));
		Assert.Equal(reason, error.Reason);
		Assert.Equal(contract, error.ServiceType);
		Assert.Equal(implementation, error.ImplementationType);
		Assert.Equal("Root", error.ContainerName);
	}

	[Fact]
	public void DuplicateAliasDiffersFromDuplicateRegistration()
	{
		var builder = new ContainerBuilder();
		var registration = builder.Register<Service>(Lifetime.Singleton).AsSelf().As<IService>();
		var alias = Assert.Throws<RegistrationException>(() => registration.AsImplementedInterfaces());
		Assert.Equal(FailureReason.DuplicateContract, alias.Reason);
		Assert.Equal(typeof(IService), alias.ServiceType);

		builder.RegisterInstance(new Service());
		var duplicate = Assert.Throws<RegistrationException>(() => builder.Build());
		Assert.Equal(FailureReason.DuplicateRegistration, duplicate.Reason);
		Assert.Equal(typeof(Service), duplicate.ServiceType);
	}

	[Theory]
	[InlineData(typeof(IService), FailureReason.InvalidImplementation)]
	[InlineData(typeof(NoPublicConstructor), FailureReason.InvalidConstructor)]
	public void ConstructionErrorReportsImplementation(Type implementation, FailureReason reason)
	{
		var builder = new ContainerBuilder("Root");
		builder.Register(implementation, Lifetime.Singleton).As<IService>();
		var error = Assert.Throws<RegistrationException>(() => builder.Build());
		Assert.Equal(reason, error.Reason);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Equal(implementation, error.ImplementationType);
		Assert.Equal("Root", error.ContainerName);
	}

	[Theory]
	[InlineData(false, FailureReason.ServiceNotRegistered)]
	[InlineData(true, FailureReason.AmbiguousRegistration)]
	public void DependencyFailureRetainsPath(bool ambiguous, FailureReason reason)
	{
		var builder = new ContainerBuilder("Root");
		builder.Register<Consumer>(Lifetime.Singleton);
		if (ambiguous)
		{
			builder.RegisterInstance<IService>(new Service());
			builder.RegisterInstance<IService>(new Service());
		}

		var error = Assert.Throws<RegistrationException>(() => builder.Build());
		Assert.Equal(reason, error.Reason);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Equal([typeof(Consumer), typeof(IService)], error.DependencyPath);
	}

	[Fact]
	public void CycleReportsAliasAndRepeatingImplementation()
	{
		var builder = new ContainerBuilder();
		builder.Register<Consumer>(Lifetime.Singleton).As<IService>();
		var error = Assert.Throws<RegistrationException>(() => builder.Build());
		Assert.Equal(FailureReason.CircularDependency, error.Reason);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Equal(typeof(Consumer), error.ImplementationType);
		Assert.Equal([typeof(Consumer), typeof(Consumer)], error.DependencyPath);
	}

	[Fact]
	public void OwnershipConflictIdentifiesChild()
	{
		var builder = new ContainerBuilder();
		var service = new Service();
		builder.RegisterInstance(service);
		using var root = builder.Build();
		var error = Assert.Throws<RegistrationException>(() =>
			root.CreateChild(child => child.RegisterInstance<IService>(service).OwnedByContainer(), "Level"));
		Assert.Equal(FailureReason.OwnershipConflict, error.Reason);
		Assert.Equal("Level", error.ContainerName);
		Assert.Equal(typeof(IService), error.ServiceType);
		Assert.Equal(typeof(Service), error.ImplementationType);
	}

	private interface IService;

	private sealed class Service : IService;

	private sealed class Consumer(IService service) : IService
	{
		public IService Service { get; } = service;
	}

	private sealed class NoPublicConstructor : IService
	{
		private NoPublicConstructor()
		{
		}
	}
}
