using Injectra.Internal.Activation;

namespace Injectra.Internal.Resolution;

internal sealed class Binding
{
	internal Container Owner { get; }
	internal Type ImplementationType { get; }
	internal Lifetime Lifetime { get; }
	internal IActivation? Activation { get; private set; }
	internal bool Prepared { get; private set; }
	internal object? Instance { get; private set; }

	internal Binding(Container owner, Type implementationType, object instance)
	{
		Owner = owner;
		ImplementationType = implementationType;
		Lifetime = Lifetime.Singleton;
		Instance = instance;
		Prepared = true;
	}

	internal Binding(Container owner, Type implementationType, Lifetime lifetime, IActivation activation)
	{
		Owner = owner;
		ImplementationType = implementationType;
		Lifetime = lifetime;
		Activation = activation;
	}

	internal IActivation RequiredActivation => Activation ?? throw new InvalidOperationException("An existing instance cannot be activated.");

	internal void Prepare(Binding[] dependencies)
	{
		if (Prepared)
			throw new InvalidOperationException("The binding is already prepared.");

		Activation = RequiredActivation.WithDependencies(dependencies);
		Prepared = true;
	}

	internal void CacheSingleton(object instance)
	{
		if (!Prepared || Lifetime != Lifetime.Singleton || Instance is not null)
			throw new InvalidOperationException("Only a prepared singleton without an instance can cache one.");

		Instance = instance;
	}
}
