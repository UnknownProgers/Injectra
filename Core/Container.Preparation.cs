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
			throw new ResolutionException($"Cannot close {definition.ImplementationType} for {contract}: {exception.Message}",
				FailureReason.GenericConstraintViolation, contract, definition.ImplementationType, Name, CapturePath(contract), exception);
		}

		var key = (definition, implementation);
		if (_closedGenerics is not null && _closedGenerics.TryGetValue(key, out var existing))
			return existing;

		_planner.CheckExpansionDepth(this, contract, implementation);
		var closed = new Binding(this, implementation, definition.Lifetime, ConstructorActivation.ForType(implementation, contract, Name));
		return _planner.PrepareCached(_closedGenerics ??= [], key, closed);
	}

	private Binding InheritBinding(Binding source)
	{
		if (_inheritedBindings is not null && _inheritedBindings.TryGetValue(source, out var existing))
			return existing;

		var inherited = new Binding(this, source.ImplementationType, Lifetime.Transient, source.RequiredActivation);
		return _planner.PrepareCached(_inheritedBindings ??= [], source, inherited);
	}

	private struct DependencyPlanner
	{
		private List<Binding>? _preparing;

		internal readonly IEnumerable<Type> ActiveTypes =>
			_preparing?.Select(binding => binding.ImplementationType) ?? Enumerable.Empty<Type>();

		internal readonly void CheckExpansionDepth(Container context, Type contract, Type implementation)
		{
			// Expanding dependencies such as A<T> -> A<List<T>> never repeat a closed type.
			if (_preparing?.Count >= 128)
				throw new RegistrationException("Generic dependency expansion exceeds the maximum preparation depth of 128.",
					FailureReason.GenericExpansionLimitExceeded, contract, implementation, context.Name, context.CapturePath(contract));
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

		internal void Prepare(Container context, Binding binding, Type? serviceType = null)
		{
			if (binding.Prepared || !ReferenceEquals(binding.Owner, context) || binding.ImplementationType.IsGenericTypeDefinition)
				return;

			if (_preparing?.Contains(binding) == true)
				throw new RegistrationException($"Circular dependency: {PreparationPath(binding.ImplementationType)}.",
					FailureReason.CircularDependency, serviceType ?? binding.ImplementationType, binding.ImplementationType,
					context.Name, context.CapturePath(binding.ImplementationType));

			(_preparing ??= []).Add(binding);
			try
			{
				var types = binding.RequiredActivation.DependencyTypes;
				var dependencies = new Binding[types.Count];
				for (var i = 0; i < types.Count; i++)
				{
					var candidates = context.FindBindings(types[i])
						?? throw new RegistrationException($"Service is not registered: {PreparationPath(types[i])}.",
							FailureReason.ServiceNotRegistered, types[i], null, context.Name, context.CapturePath(types[i]));

					if (candidates.Length != 1)
						throw new RegistrationException($"Multiple registrations for {types[i]}: {PreparationPath(types[i])}.",
							FailureReason.AmbiguousRegistration, types[i], null, context.Name, context.CapturePath(types[i]));

					var dependency = candidates[0];
					Prepare(context, dependency, types[i]);
					dependencies[i] = dependency;
				}
				binding.Prepare(dependencies);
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
