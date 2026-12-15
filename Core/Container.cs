using System.Diagnostics.CodeAnalysis;
using Injectra.Internal;
using Injectra.Internal.Resolution;

namespace Injectra;

/// <summary>A container and its owned singleton services. Concurrent use is unsupported.</summary>
public sealed partial class Container : IResolver, IDisposable
{
	private Container? _parent;
	// Local registrations only; ancestors keep their own tables.
	private readonly Dictionary<RuntimeTypeHandle, Binding[]> _bindings;
	private List<Container>? _children;
	private List<Binding>? _path;
	private InstanceTracker _instances;
	private DependencyPlanner _planner;
	private Binding[]? _resolverBindings;
	private Binding[] ResolverBindings => _resolverBindings ??=
		[new Binding(this, typeof(IResolver), this)];
	// Canonical inherited binding -> child plan. Aliases share a single plan.
	private Dictionary<Binding, Binding>? _inheritedBindings;
	// Inherited and closed generic contracts requested by this container.
	private Dictionary<RuntimeTypeHandle, Binding[]>? _lookupCache;

	private Dictionary<(Binding Definition, Type Implementation), Binding>? _closedGenerics;
	private IContainerObserver[] _observers = [];
	private State _state = State.Preparing;
	private int _activeOperations;
	internal bool IsRoot => _parent is null;
	internal bool IsDisposed => _state is State.Disposing or State.Disposed;
	internal bool IsPrepared => _state == State.Active;
	internal IReadOnlyList<Container> Children => _children is null ? Array.Empty<Container>() : _children;

	/// <summary>Gets the optional diagnostic name specified by the builder. Null by default.</summary>
	public string? Name { get; }

	internal Container(Dictionary<RuntimeTypeHandle, Binding[]> bindings, Container? parent = null, string? name = null)
	{
		Name = name;
		_bindings = bindings;
		_parent = parent;
		_diagnosticIds = parent?._diagnosticIds ?? new DiagnosticIdSequence();
		_diagnosticId = _diagnosticIds.Next();
	}

	/// <summary>Builds a child container with optional local registrations and inherited parent contracts.</summary>
	/// <param name="configure">Configures local registrations before the child is built.</param>
	/// <param name="name">Optional diagnostic name. Defaults to null.</param>
	/// <returns>A child container owned by this container.</returns>
	/// <exception cref="ObjectDisposedException">This container was disposed.</exception>
	/// <exception cref="RegistrationException">The child's registrations or constructor graph are invalid.</exception>
	/// <exception cref="InvalidOperationException">The callback attempts to build its builder directly.</exception>
	/// <remarks>
	/// Callback exceptions propagate. Only local registrations are stored directly.
	/// Inherited contracts are cached on demand. Singletons retain their owner's context;
	/// transient graphs are prepared for this child and use its overrides.
	/// </remarks>
	public Container CreateChild(Action<ContainerBuilder>? configure = null, string? name = null) => CreateChildCore(configure, null, name);

	/// <summary>Builds and prepares a child before notifying lifecycle dispatch.</summary>
	/// <param name="configure">Optional local service registrations.</param>
	/// <param name="prepare">Called after eager creation and before lifecycle attachment and initialization.</param>
	/// <param name="name">Optional diagnostic name. Defaults to null.</param>
	/// <returns>The prepared child container.</returns>
	/// <exception cref="ArgumentNullException">The preparation callback is null.</exception>
	/// <exception cref="ObjectDisposedException">This container or the child has been disposed.</exception>
	/// <exception cref="RegistrationException">The child's registrations or dependencies are invalid.</exception>
	/// <exception cref="InvalidOperationException">Configuration attempts to build the builder directly.</exception>
	/// <exception cref="AggregateException">Preparation or lifecycle setup fails and cleanup also fails.</exception>
	/// <remarks>
	/// Callback exceptions propagate and dispose the child. Descendants join after their enclosing preparation completes.
	/// Creation during a lifecycle callback still defers attachment until traversal ends.
	/// </remarks>
	public Container CreateChild(Action<ContainerBuilder>? configure, Action<Container> prepare, string? name = null)
	{
		ArgumentNullException.ThrowIfNull(prepare);
		return CreateChildCore(configure, prepare, name);
	}

	private Container CreateChildCore(Action<ContainerBuilder>? configure, Action<Container>? prepare, string? name = null)
	{
		ThrowIfDisposed();
		var builder = new ContainerBuilder(this, name);
		configure?.Invoke(builder);
		var child = builder.BuildChild(prepare);
		try
		{
			if (IsPrepared)
				NotifyChildPrepared(child);
			return child;
		}
		catch (Exception setupError)
		{
			try
			{
				child.Dispose();
			}
			catch (Exception cleanupError)
			{
				throw new AggregateException("Child setup and cleanup failed.", setupError, cleanupError);
			}
			throw;
		}
	}

	internal void CompletePreparation()
	{
		ThrowIfDisposed();
		if (_state != State.Preparing)
			throw new InvalidOperationException("Container preparation has already completed.");

		_state = State.Active;
		if (_observers.Length == 0 || _children is null)
			return;
		for (var i = 0; i < _children.Count; i++)
			NotifyChildPrepared(_children[i]);
	}

	/// <inheritdoc />
	public bool IsRegistered<T>() => IsRegistered(typeof(T));

	/// <inheritdoc />
	public bool IsRegistered(Type serviceType)
	{
		ThrowIfDisposed();
		ArgumentNullException.ThrowIfNull(serviceType);
		return serviceType == typeof(IResolver) || FindLocalBindings(serviceType) is not null || FindParentBindings(serviceType) is not null;
	}

	/// <inheritdoc />
	public T Resolve<T>()
	{
		ThrowIfDisposed();
		return (T)ResolveInternal(typeof(T));
	}

	/// <inheritdoc />
	public object Resolve(Type serviceType)
	{
		ThrowIfDisposed();
		ArgumentNullException.ThrowIfNull(serviceType);
		if (_bindings.TryGetValue(serviceType.TypeHandle, out var local) && local.Length == 1 && local[0].Prepared)
			return local[0].Instance ?? ResolveBinding(local[0], serviceType);

		if (serviceType.ContainsGenericParameters)
			throw OpenGenericError(serviceType);

		return ResolveInternal(serviceType);
	}

	/// <inheritdoc />
	public bool TryResolve<T>([MaybeNullWhen(false)] out T service)
	{
		ThrowIfDisposed();
		var instance = ResolveOptional(typeof(T));
		service = instance is null ? default : (T)instance;
		return instance is not null;
	}

	/// <inheritdoc />
	public bool TryResolve(Type serviceType, [NotNullWhen(true)] out object? service)
	{
		ThrowIfDisposed();
		ArgumentNullException.ThrowIfNull(serviceType);
		if (serviceType.ContainsGenericParameters)
			throw OpenGenericError(serviceType);

		service = ResolveOptional(serviceType);
		return service is not null;
	}

	private object ResolveInternal(Type serviceType) => ResolveOptional(serviceType)
		?? throw MissingServiceError(serviceType);

	private object? ResolveOptional(Type serviceType)
	{
		var binding = FindBinding(serviceType);
		if (binding is null)
			return null;

		if (!binding.Prepared)
			_planner.Prepare(this, binding);

		if (ReferenceEquals(binding.Owner, this) && binding.Instance is { } instance)
			return instance;

		return ResolveBinding(binding, serviceType);
	}

	/// <inheritdoc />
	public IReadOnlyList<T> ResolveAll<T>()
	{
		ThrowIfDisposed();
		return ResolveAllInternal<T>(typeof(T));
	}

	/// <inheritdoc />
	public IReadOnlyList<object> ResolveAll(Type serviceType)
	{
		ThrowIfDisposed();
		ArgumentNullException.ThrowIfNull(serviceType);
		if (serviceType.ContainsGenericParameters)
			throw OpenGenericError(serviceType);

		return ResolveAllInternal<object>(serviceType);
	}

	private IReadOnlyList<T> ResolveAllInternal<T>(Type serviceType)
	{
		var bindings = FindBindings(serviceType);
		if (bindings is null)
			return Array.Empty<T>();

		var results = new T[bindings.Length];
		for (var i = 0; i < bindings.Length; i++)
		{
			if (!bindings[i].Prepared)
				_planner.Prepare(this, bindings[i]);

			results[i] = (T)ResolveBinding(bindings[i], serviceType);
		}
		return results;
	}

	internal T[] ResolveLocalSingletons<T>() where T : class
	{
		var bindings = FindLocalBindings(typeof(T));
		if (bindings is null)
			return [];

		foreach (var binding in bindings)
			if (binding.Lifetime != Lifetime.Singleton)
				throw new RegistrationException($"Contract {typeof(T)} requires singleton or instance registrations.",
					FailureReason.InvalidLifetime, typeof(T), binding.ImplementationType, Name);

		var results = new T[bindings.Length];
		for (var i = 0; i < bindings.Length; i++)
		{
			var binding = bindings[i];
			if (binding.ImplementationType.IsGenericTypeDefinition)
				binding = CloseGeneric(binding, typeof(T));

			if (!binding.Prepared)
				_planner.Prepare(this, binding);

			results[i] = (T)ResolveBinding(binding, typeof(T));
		}

		return results;
	}

	internal void BeginOperation()
	{
		ThrowIfDisposed();
		_activeOperations++;
	}

	internal void EndOperation() => _activeOperations--;

	private Binding[]? FindParentBindings(Type type)
	{
		for (var current = _parent; current is not null; current = current._parent)
			if (current.FindLocalBindings(type) is { } bindings)
				return bindings;
		return null;
	}

	private Binding[]? FindLocalBindings(Type type)
	{
		if (_bindings.TryGetValue(type.TypeHandle, out var exact))
			return exact;

		if (type.IsConstructedGenericType && _bindings.TryGetValue(type.GetGenericTypeDefinition().TypeHandle, out var open))
			return open;

		return null;
	}

	private Binding? FindBinding(Type type)
	{
		var bindings = FindBindings(type);
		if (bindings is null)
			return null;

		if (bindings.Length != 1)
			throw new ResolutionException($"Multiple registrations for {type}. Use ResolveAll to request all services.",
				FailureReason.AmbiguousRegistration, type, containerName: Name, dependencyPath: CapturePath(type));

		return bindings[0];
	}

	private Binding[]? FindBindings(Type type)
	{
		var handle = type.TypeHandle;
		if (handle.Equals(typeof(IResolver).TypeHandle))
			return ResolverBindings;

		if (_bindings.TryGetValue(handle, out var local))
			return local;

		if (_lookupCache is not null && _lookupCache.TryGetValue(handle, out var cached))
			return cached;

		var source = FindLocalBindings(type) ?? FindParentBindings(type);
		if (source is null)
			return null;

		var bindings = new Binding[source.Length];
		for (var i = 0; i < source.Length; i++)
		{
			var binding = source[i];
			if (binding.ImplementationType.IsGenericTypeDefinition)
				bindings[i] = CloseGeneric(binding, type);
			else if (binding.Lifetime == Lifetime.Singleton)
				bindings[i] = binding;
			else
				bindings[i] = InheritBinding(binding);
		}

		if (bindings.All(binding => binding.Prepared))
			(_lookupCache ??= []).TryAdd(handle, bindings);

		return bindings;
	}

	internal object ResolveBinding(Binding binding, Type? serviceType = null)
	{
		ThrowIfDisposed();
		if (!ReferenceEquals(binding.Owner, this))
			return binding.Owner.ResolveBinding(binding, serviceType);

		if (binding.Instance is { } instance)
			return instance;

		if (_path?.Contains(binding) == true)
			throw CycleError(binding, serviceType);

		(_path ??= []).Add(binding);
		try
		{
			instance = binding.RequiredActivation.Create(this) ?? throw NullFactoryError(binding, serviceType);
			if (binding.Lifetime == Lifetime.Singleton)
			{
				_instances.TrackSingleton(instance, _parent);
				binding.CacheSingleton(instance);
			}
			return instance;
		}
		finally
		{
			_path.RemoveAt(_path.Count - 1);
		}
	}

	internal void RegisterInstance(object instance, bool owned, Type[] contracts) => _instances.Register(instance, owned, this, contracts);

	internal void AttachChild(Container child)
	{
		ThrowIfDisposed();
		(_children ??= []).Add(child);
	}

	internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(IsDisposed, this);

	internal bool HasObserver<T>() where T : IContainerObserver
	{
		foreach (var observer in _observers)
			if (observer is T)
				return true;

		return false;
	}

	// Copy on subscription changes so callbacks can detach during notification.
	internal void Subscribe(IContainerObserver observer)
	{
		ThrowIfDisposed();
		_observers = _observers.Length == 0 ? [observer] : [.. _observers, observer];
	}

	internal void Unsubscribe(IContainerObserver observer)
	{
		for (var i = 0; i < _observers.Length; i++)
		{
			if (!ReferenceEquals(_observers[i], observer))
				continue;

			_observers = _observers.Length == 1 ? [] : [.. _observers.AsSpan(0, i), .. _observers.AsSpan(i + 1)];
			return;
		}
	}

	private void NotifyChildPrepared(Container child)
	{
		foreach (var observer in _observers)
			observer.ChildPrepared(child);
	}

	private void NotifyClosing()
	{
		var observers = _observers;
		_observers = [];
		foreach (var observer in observers)
			observer.Closing();

		if (_children is not null)
			foreach (var child in _children)
				child.NotifyClosing();
	}

	/// <summary>Disposes children, then owned instances in reverse acquisition order, and releases container references.</summary>
	/// <exception cref="AggregateException">One or more owned objects failed to dispose; remaining cleanup still runs.</exception>
	/// <exception cref="InvalidOperationException">A service is being created in the subtree, or an active operation guards disposal, such as a root lifecycle traversal.</exception>
	/// <remarks>
	/// Cleanup is synchronous, including inside child lifecycle callbacks. Do not use disposed services after this call.
	/// Repeated calls do nothing. Transients and externally owned instances are not disposed.
	/// Local lifecycle dispatchers in the subtree are stopped before owned services are released.
	/// </remarks>
	public void Dispose()
	{
		if (IsDisposed)
			return;

		EnsureNotResolving();
		_state = State.Disposing;
		NotifyClosing();
		List<Exception>? errors = null;
		// Detach the list so a closing child cannot remove entries during iteration.
		var children = _children;
		_children = null;
		DisposeInReverse(children, ref errors);
		_instances.DisposeOwned(ref errors);
		_bindings.Clear();
		_inheritedBindings?.Clear();
		_lookupCache?.Clear();
		_closedGenerics?.Clear();
		_parent?._children?.Remove(this);
		_parent = null;
		_state = State.Disposed;

		if (errors is not null)
			throw new AggregateException(errors);
	}

	private static void DisposeInReverse<T>(List<T>? items, ref List<Exception>? errors) where T : IDisposable
	{
		if (items is null)
			return;

		for (var i = items.Count - 1; i >= 0; i--)
		{
			try
			{
				items[i].Dispose();
			}
			catch (Exception exception)
			{
				(errors ??= []).Add(exception);
			}
		}
	}

	private void EnsureNotResolving()
	{
		if (_path is { Count: > 0 } || _activeOperations != 0)
			throw new InvalidOperationException("A container cannot be disposed while it is creating a service or running a callback.");

		if (_children is not null)
			foreach (var child in _children)
				child.EnsureNotResolving();
	}

	private Type[] CapturePath(Type? requested = null)
	{
		var path = _planner.ActiveTypes;
		if (_path is { Count: > 0 })
			path = _path.Select(binding => binding.ImplementationType).Concat(path);
		return requested is null ? path.ToArray() : path.Append(requested).ToArray();
	}

	private static string FormatPath(Type[] path) => string.Join(" -> ", path.Select(type => type.Name));

	private ResolutionException MissingServiceError(Type type)
	{
		var path = CapturePath(type);
		return new ResolutionException($"Service is not registered: {FormatPath(path)}.",
			FailureReason.ServiceNotRegistered, type, containerName: Name, dependencyPath: path);
	}

	private ResolutionException OpenGenericError(Type type) =>
		new("An open generic type cannot be resolved directly.", FailureReason.OpenGenericResolution, type,
			containerName: Name, dependencyPath: CapturePath(type));

	private ResolutionException CycleError(Binding binding, Type? serviceType)
	{
		var path = CapturePath(binding.ImplementationType);
		return new ResolutionException($"Circular dependency: {FormatPath(path)}.",
			FailureReason.CircularDependency, serviceType, binding.ImplementationType, Name, path);
	}

	private ResolutionException NullFactoryError(Binding binding, Type? serviceType)
	{
		var path = CapturePath();
		return new ResolutionException($"Factory returned null: {FormatPath(path)}.",
			FailureReason.FactoryReturnedNull, serviceType, binding.ImplementationType, Name, path);
	}

	private enum State : byte
	{
		Preparing,
		Active,
		Disposing,
		Disposed
	}
}
