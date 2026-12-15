namespace Injectra;

/// <summary>Identifies the cause of an Injectra registration or resolution failure.</summary>
public enum FailureReason
{
	/// <summary>No structured reason was supplied.</summary>
	Unknown,
	/// <summary>The requested service has no registration.</summary>
	ServiceNotRegistered,
	/// <summary>Several registrations match a single-service request.</summary>
	AmbiguousRegistration,
	/// <summary>A contract that requires uniqueness was registered more than once.</summary>
	DuplicateRegistration,
	/// <summary>A registration exposes the same contract more than once.</summary>
	DuplicateContract,
	/// <summary>A dependency chain contains a cycle.</summary>
	CircularDependency,
	/// <summary>The implementation type cannot be constructed.</summary>
	InvalidImplementation,
	/// <summary>The implementation lacks a unique public constructor.</summary>
	InvalidConstructor,
	/// <summary>The implementation does not satisfy the requested contract.</summary>
	InvalidContract,
	/// <summary>The registration lifetime is unsupported for this operation.</summary>
	InvalidLifetime,
	/// <summary>The open generic implementation and contract are incompatible.</summary>
	InvalidGenericContract,
	/// <summary>The requested type arguments cannot close the implementation.</summary>
	GenericConstraintViolation,
	/// <summary>Generic dependency expansion exceeded the preparation depth limit.</summary>
	GenericExpansionLimitExceeded,
	/// <summary>A resolution request contains unbound generic parameters.</summary>
	OpenGenericResolution,
	/// <summary>A factory returned null.</summary>
	FactoryReturnedNull,
	/// <summary>The contract is reserved by the container.</summary>
	ReservedContract,
	/// <summary>The requested instance ownership conflicts with an ancestor.</summary>
	OwnershipConflict,
	/// <summary>The same instance was registered twice for a lifecycle phase.</summary>
	DuplicateLifecycleParticipant
}
