using Injectra.Internal.Activation;
using Injectra.Internal.Resolution;

namespace Injectra;

public sealed partial class Container
{
	internal void PrepareBindings()
	{
		foreach (var bindings in _bindings.Values)
		foreach (var binding in bindings)
			_planner.Prepare(this, binding);
	}

	private Binding CloseGeneric(Binding definition, Type contract)
	{
		var owner = definition.Lifetime == Lifetime.Singleton ? definition.Owner : this;
		if (!ReferenceEquals(owner, this))
			return owner.CloseGeneric(definition, contract);

		Type implementation;
		try
		{
			implementation = definition.ImplementationType.MakeGenericType(contract.GetGenericArguments());
		}
		catch (ArgumentException exception)
		{
			throw new ResolutionException($"Cannot close {definition.ImplementationType} for {contract}: {exception.Message}");
		}

		var key = (definition, implementation);
		if (_closedGenerics is not null && _closedGenerics.TryGetValue(key, out var existing))
			return existing;

		_planner.CheckExpansionDepth();
		var closed = new Binding(implementation, definition.Lifetime)
		{
			Owner = this,
			Activation = ConstructorActivation.ForType(implementation)
		};
		return _planner.PrepareCached(_closedGenerics ??= [], key, closed);
	}

	private Binding InheritBinding(Binding source)
	{
		if (_inheritedBindings is not null && _inheritedBindings.TryGetValue(source, out var existing))
			return existing;

		var inherited = new Binding(source.ImplementationType, Lifetime.Transient)
		{
			Owner = this,
			Activation = source.Activation
		};
		return _planner.PrepareCached(_inheritedBindings ??= [], source, inherited);
	}

	private struct DependencyPlanner
	{
		private List<Binding>? _preparing;

		internal readonly void CheckExpansionDepth()
		{
			// Expanding dependencies such as A<T> -> A<List<T>> never repeat a closed type.
			if (_preparing?.Count >= 128)
				throw new RegistrationException("Generic dependency expansion exceeds the maximum preparation depth of 128.");
		}

		internal Binding PrepareCached<TKey>(Dictionary<TKey, Binding> cache, TKey key, Binding binding) where TKey : notnull
		{
			// Publish before traversal so recursive edges reach the same binding for cycle detection.
			cache.Add(key, binding);
			try
			{
				Prepare(binding.Owner, binding);
				return binding;
			}
			catch
			{
				cache.Remove(key);
				throw;
			}
		}

		internal void Prepare(Container context, Binding binding)
		{
			if (binding.Prepared || !ReferenceEquals(binding.Owner, context) || binding.ImplementationType.IsGenericTypeDefinition)
				return;

			if (_preparing?.Contains(binding) == true)
				throw new RegistrationException($"Circular dependency: {PreparationPath(binding.ImplementationType)}.");

			if (binding.Instance is not null)
			{
				binding.Prepared = true;
				return;
			}

			(_preparing ??= []).Add(binding);
			try
			{
				var types = binding.Activation.DependencyTypes;
				var dependencies = new Binding[types.Count];
				for (var i = 0; i < types.Count; i++)
				{
					var candidates = context.FindBindings(types[i])
						?? throw new RegistrationException($"Service is not registered: {PreparationPath(types[i])}.");

					if (candidates.Length != 1)
						throw new RegistrationException($"Multiple registrations for {types[i]}: {PreparationPath(types[i])}.");

					var dependency = candidates[0];
					Prepare(context, dependency);
					dependencies[i] = dependency;
				}
				binding.Activation = binding.Activation.WithDependencies(dependencies);
				binding.Prepared = true;
			}
			finally
			{
				_preparing.RemoveAt(_preparing.Count - 1);
			}
		}

		private readonly string PreparationPath(Type type) => string.Join(" -> ",
			_preparing!.Select(binding => binding.ImplementationType.Name).Append(type.Name));
	}
}
