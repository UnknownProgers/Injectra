using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Injectra.Generator;

/// <summary>Emits direct constructors for statically visible Injectra registrations and closed resolutions.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class ConstructorGenerator : IIncrementalGenerator
{
	/// <inheritdoc />
	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		// Syntax is collected for cross-registration inference; symbols stay inside a single generation pass.
		var calls = context.SyntaxProvider.CreateSyntaxProvider(
			static (node, _) => node is InvocationExpressionSyntax invocation &&
				invocation.Expression is MemberAccessExpressionSyntax member &&
				member.Name.Identifier.ValueText is KnownNames.RegisterMethod or KnownNames.ResolveMethod
					or KnownNames.ResolveAllMethod or KnownNames.TryResolveMethod,
			static (syntax, _) => (InvocationExpressionSyntax)syntax.Node);

		var constructors = calls.Collect().Combine(context.CompilationProvider)
			.SelectMany(static (input, token) => Discover(input.Right, input.Left, token))
			.WithTrackingName("Injectra.Constructors");
		var registrations = constructors.Select(static (constructor, _) => Render(constructor))
			.WithTrackingName("Injectra.Registrations");
		context.RegisterSourceOutput(registrations.Collect(), static (output, sources) => Emit(output, sources));
	}

	private static ImmutableArray<ConstructorDescription> Discover(Compilation compilation,
		ImmutableArray<InvocationExpressionSyntax> calls, CancellationToken token)
	{
		var descriptions = ImmutableArray.CreateBuilder<ConstructorDescription>();
		foreach (var type in GenericConstructorDiscovery.Find(compilation, calls, token))
		{
			token.ThrowIfCancellationRequested();
			if (Describe(type, compilation) is { } description)
				descriptions.Add(description);
		}

		descriptions.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
		return descriptions.ToImmutable();
	}

	private static ConstructorDescription? Describe(INamedTypeSymbol type, Compilation compilation)
	{
		var constructors = type.InstanceConstructors.Where(ctor => ctor.DeclaredAccessibility == Accessibility.Public).ToArray();
		if (constructors.Length != 1)
			return null;

		var constructor = constructors[0];
		if (GetFallbackReason(type, constructor, compilation) is not null)
			return null;

		return new ConstructorDescription(Name(type), constructor.Parameters.Select(parameter => Name(parameter.Type)).ToImmutableArray());
	}

	internal static string? GetFallbackReason(INamedTypeSymbol type, IMethodSymbol constructor, Compilation compilation)
	{
		// Another generator may supply a constructor for a partial type later in this compilation.
		// Leave activation to the runtime instead of assuming its implicit constructor survives.
		if (constructor.IsImplicitlyDeclared && type.DeclaringSyntaxReferences.Any(reference =>
			    reference.GetSyntax() is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
			return "another generator may replace the implicit partial constructor";

		if (constructor.Parameters.Any(parameter => parameter.RefKind != RefKind.None || !CanName(parameter.Type, compilation)))
			return "a constructor parameter cannot be passed directly";

		// A reflection fallback preserves existing behavior for constructors requiring object initializers or forbidden direct calls.
		var setsRequiredMembers = compilation.GetTypeByMetadataName(KnownNames.SetsRequiredMembersAttribute);
		if (HasRequiredMembers(type) && !HasAttribute(constructor, setsRequiredMembers))
			return "the constructor does not declare that it sets required members";
		var obsolete = compilation.GetTypeByMetadataName(KnownNames.ObsoleteAttribute);
		if (IsObsoleteError(type, obsolete) || IsObsoleteError(constructor, obsolete))
			return "direct construction is marked obsolete with an error";

		return null;
	}

	private static string Render(ConstructorDescription constructor)
	{
		var name = constructor.Name;
		var parameters = constructor.Parameters;
		var dependencies = string.Join(",\n", parameters.Select(parameter => $"typeof({parameter})"));
		var arguments = string.Join(",\n", parameters.Select((parameter, index) =>
			$"context.{KnownNames.ResolveArgument}<{parameter}>({index})"));

		var dependencyArray = parameters.Length == 0
			? "global::System.Type.EmptyTypes"
			: $$"""
			    new global::System.Type[]
			    {
			    {{Indent(dependencies, 1)}}
			    }
			    """;
		var creation = parameters.Length == 0
			? $"new {name}()"
			: $$"""
			    new {{name}}(
			    {{Indent(arguments, 1)}})
			    """;
		var registrationArguments = string.Join(",\n",
			$"typeof({name})", dependencyArray, $"static context => {creation}");

		var registrationSource = $$"""
		                           global::{{KnownNames.GeneratedConstructors}}.{{KnownNames.RegisterGeneratedConstructor}}(
		                           {{Indent(registrationArguments, 1)}});
		                           """;
		return Indent(registrationSource, 2);
	}

	private static string Indent(string text, int depth)
	{
		var prefix = new string('\t', depth);
		return prefix + text.Replace("\n", "\n" + prefix);
	}

	internal static bool CanGenerate(INamedTypeSymbol type, Compilation compilation) =>
		type.TypeKind == TypeKind.Class && !type.IsAbstract && !type.IsStatic &&
		SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly) && CanName(type, compilation);

	internal static bool CanName(ITypeSymbol type, Compilation compilation)
	{
		if (type.TypeKind is TypeKind.TypeParameter or TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer || type.IsRefLikeType)
			return false;
		if (type is IArrayTypeSymbol array)
			return CanName(array.ElementType, compilation);
		if (type is not INamedTypeSymbol named)
			return false;
		return !named.IsUnboundGenericType && !named.IsFileLocal &&
			compilation.IsSymbolAccessibleWithin(named, compilation.Assembly) &&
			(named.ContainingType is null || CanName(named.ContainingType, compilation)) &&
			named.TypeArguments.All(argument => CanName(argument, compilation));
	}

	private static bool HasRequiredMembers(INamedTypeSymbol type)
	{
		for (var current = type; current is not null; current = current.BaseType)
			if (current.GetMembers().Any(member => member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true }))
				return true;
		return false;
	}

	private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol? attributeType) =>
		attributeType is not null && symbol.GetAttributes().Any(attribute =>
			SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType));

	private static bool IsObsoleteError(ISymbol symbol, INamedTypeSymbol? obsoleteAttribute) =>
		obsoleteAttribute is not null && symbol.GetAttributes().Any(attribute =>
			SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, obsoleteAttribute) &&
			attribute.ConstructorArguments.Length > 1 && attribute.ConstructorArguments[1].Value is true);

	internal static string Name(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

	private static void Emit(SourceProductionContext context, ImmutableArray<string> sources)
	{
		var registrations = sources
			.Distinct(StringComparer.Ordinal)
			.OrderBy(source => source, StringComparer.Ordinal)
			.ToArray();
		if (registrations.Length == 0)
			return;

		var source = $$"""
		               // <auto-generated/>
		               #nullable enable
		               #pragma warning disable CS0612, CS0618
		               namespace Injectra.Generated;

		               internal static class ConstructorModule
		               {
		               	[global::{{KnownNames.ModuleInitializerAttribute}}]
		               	internal static void Initialize()
		               	{
		               {{string.Join("\n", registrations)}}
		               	}
		               }
		               """;

		// Raw templates may have CRLF after checkout on Windows; emitted sources always use LF and no BOM.
		source = source.Replace("\r\n", "\n") + "\n";
		context.AddSource("Injectra.Constructors.g.cs", SourceText.From(source, new UTF8Encoding(false)));
	}
}
