namespace Injectra.Lifecycle.Internal;

internal interface IPhase
{
	void Detach();
}

internal sealed class Phase<TParticipant, TArgument> : IPhase where TParticipant : class
{
	private readonly TParticipant[] _participants;
	private readonly Action<TParticipant, TArgument> _invoke;
	private readonly HashSet<TParticipant> _attached;

	internal Phase(TParticipant[] participants, Action<TParticipant, TArgument> invoke, HashSet<TParticipant> attached,
		string? containerName)
	{
		_participants = participants;
		_invoke = invoke;
		_attached = attached;
		for (var i = 0; i < participants.Length; i++)
		{
			if (attached.Add(participants[i]))
				continue;

			// Roll back only this phase's successful additions, preserving the original participant.
			for (var j = 0; j < i; j++)
				attached.Remove(participants[j]);
			throw new RegistrationException($"The same participant is already attached for {typeof(TParticipant)}.",
				FailureReason.DuplicateLifecycleParticipant, typeof(TParticipant), participants[i].GetType(), containerName);
		}
	}

	public void Detach()
	{
		foreach (var participant in _participants)
			_attached.Remove(participant);
	}

	internal void Dispatch(Container container, TArgument argument)
	{
		foreach (var participant in _participants)
		{
			if (container.IsDisposed)
				break;
			_invoke(participant, argument);
		}
	}
}
