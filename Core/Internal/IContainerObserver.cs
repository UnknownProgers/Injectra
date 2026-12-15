namespace Injectra.Internal;

internal interface IContainerObserver
{
	void ChildPrepared(Container child);

	// Runs synchronously before owned services are released. Implementations must not throw.
	void Closing();
}
