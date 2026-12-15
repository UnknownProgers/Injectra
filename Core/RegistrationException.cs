namespace Injectra;

/// <summary>Reports an invalid registration or constructor dependency graph.</summary>
public sealed class RegistrationException : ArgumentException
{
	/// <summary>Creates a message-only exception with an unknown reason.</summary>
	public RegistrationException(string message) : base(message)
	{
	}

	internal RegistrationException(string message, FailureReason reason, Type? serviceType = null, Type? implementationType = null,
		string? containerName = null, Type[]? dependencyPath = null, Exception? innerException = null) : base(message, innerException)
	{
		Reason = reason;
		ServiceType = serviceType;
		ImplementationType = implementationType;
		ContainerName = containerName;
		if (dependencyPath is not null)
			DependencyPath = Array.AsReadOnly(dependencyPath);
	}

	/// <summary>Gets the machine-readable failure reason.</summary>
	public FailureReason Reason { get; }

	/// <summary>Gets the requested contract when known.</summary>
	public Type? ServiceType { get; }

	/// <summary>Gets the implementation involved in the failure when known.</summary>
	public Type? ImplementationType { get; }

	/// <summary>Gets the name of the container reporting the failure, if available.</summary>
	public string? ContainerName { get; }

	/// <summary>Gets the local dependency path in traversal order, or an empty list when unavailable.</summary>
	public IReadOnlyList<Type> DependencyPath { get; } = Array.Empty<Type>();
}
