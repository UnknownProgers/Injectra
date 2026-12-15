using Injectra.Internal;

namespace Injectra.Lifecycle.Internal;

internal sealed class LifecycleDispatcher(Container container, InjectraLifecycle lifecycle) : IDisposable, IContainerObserver
{
	private Container? _container = container;
	private Dictionary<RuntimeTypeHandle, IPhase>? _phases;
	internal bool IsStopped => _container is null;

	internal void AddPhase(RuntimeTypeHandle type, IPhase phase) => (_phases ??= []).Add(type, phase);

	void IContainerObserver.ChildPrepared(Container child) => lifecycle.ChildPrepared(child);

	void IContainerObserver.Closing() => Dispose();

	internal void Initialize() => Dispatch<IInitializable, byte>(0);

	internal void Dispatch<TPhase, TArgument>(TArgument argument) where TPhase : class
	{
		var source = _container;
		if (source is not null && _phases is not null && _phases.TryGetValue(typeof(TPhase).TypeHandle, out var phase))
			((Phase<TPhase, TArgument>)phase).Dispatch(source, argument);
	}

	public void Dispose()
	{
		if (_container is null)
			return;

		_container.Unsubscribe(this);
		_container = null;
		if (_phases is not null)
			foreach (var phase in _phases.Values)
				phase.Detach();
		_phases = null;
		lifecycle.DispatcherStopped();
	}
}
