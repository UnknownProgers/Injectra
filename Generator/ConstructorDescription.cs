using System.Collections.Immutable;

namespace Injectra.Generator;

// Keep Roslyn symbols out of the rendering cache. Only the emitted type names affect the call.
internal readonly struct ConstructorDescription(string name, ImmutableArray<string> parameters) : IEquatable<ConstructorDescription>
{
	internal string Name { get; } = name;
	internal ImmutableArray<string> Parameters { get; } = parameters;

	public bool Equals(ConstructorDescription other) =>
		Name == other.Name && Parameters.SequenceEqual(other.Parameters, StringComparer.Ordinal);

	public override bool Equals(object? obj) => obj is ConstructorDescription other && Equals(other);

	public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Name);
}
