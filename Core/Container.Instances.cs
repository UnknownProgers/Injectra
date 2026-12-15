namespace Injectra;

public sealed partial class Container
{
	// Keep the tracker inline so empty containers need no additional allocation.
	private struct InstanceTracker
	{
		private HashSet<object>? _external;
		private HashSet<object>? _owned;
		private List<IDisposable>? _disposables;

		internal readonly bool Owns(object instance) => _owned?.Contains(instance) == true;

		private readonly bool Manages(object instance) => _external?.Contains(instance) == true || Owns(instance);

		private static bool ManagedByAncestor(object instance, Container? parent)
		{
			for (var current = parent; current is not null; current = current._parent)
				if (current._instances.Manages(instance))
					return true;

			return false;
		}

		internal void Register(object instance, bool owned, Container context, Type[] contracts)
		{
			if (!owned)
			{
				if (!Owns(instance))
					(_external ??= new HashSet<object>(ReferenceEqualityComparer.Instance)).Add(instance);
				return;
			}

			if (ManagedByAncestor(instance, context._parent))
				throw new RegistrationException("An instance already managed by an ancestor cannot transfer ownership to a child.",
					FailureReason.OwnershipConflict, contracts.Length == 1 ? contracts[0] : null, instance.GetType(), context.Name);

			_external?.Remove(instance);
			TakeOwnership(instance);
		}

		internal void TrackSingleton(object instance, Container? parent)
		{
			// A factory may return an external instance or a service managed by an ancestor.
			if (_external?.Contains(instance) != true && !ManagedByAncestor(instance, parent))
				TakeOwnership(instance);
		}

		private void TakeOwnership(object instance)
		{
			_owned ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
			if (_owned.Add(instance) && instance is IDisposable disposable)
				(_disposables ??= []).Add(disposable);
		}

		internal void DisposeOwned(ref List<Exception>? errors)
		{
			DisposeInReverse(_disposables, ref errors);
			this = default;
		}
	}
}
