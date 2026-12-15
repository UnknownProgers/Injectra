using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Injectra.Generator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed partial class RegistrationAnalyzer : DiagnosticAnalyzer
{
	private const string Category = "Injectra.Registration";

	private static readonly DiagnosticDescriptor MissingConstructor = new(
		"INJ001", "Missing public constructor", "'{0}' has no public constructor. Provide a public constructor or register a factory.",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor MultipleConstructors = new(
		"INJ002", "Multiple public constructors", "'{0}' has multiple public constructors. Expose one public constructor or register a factory.",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor AbstractImplementation = new(
		"INJ003", "Implementation must be concrete", "'{0}' cannot be constructed. Register a concrete implementation or provide a factory.",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor ReflectionFallback = new(
		"INJ004", "Constructor uses reflection", "Injectra falls back to reflection for '{0}' because {1}",
		Category, DiagnosticSeverity.Info, isEnabledByDefault: true);

	public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
		[MissingConstructor, MultipleConstructors, AbstractImplementation, ReflectionFallback,
			InvalidGenericContract, TransientNonLazy, DuplicateContract, ReservedResolver];

	public override void Initialize(AnalysisContext context)
	{
		context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
		context.EnableConcurrentExecution();
		context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
	}

	private static void AnalyzeInvocation(OperationAnalysisContext context)
	{
		var call = (IInvocationOperation)context.Operation;
		var method = call.TargetMethod;
		var assembly = method.ContainingAssembly;
		if (method.Name is not (KnownNames.RegisterMethod or KnownNames.RegisterInstanceMethod) || assembly?.Name != KnownNames.CoreAssembly ||
		    !SymbolEqualityComparer.Default.Equals(method.ContainingType, assembly.GetTypeByMetadataName(KnownNames.ContainerBuilder)))
			return;

		var implementation = RegisteredType(call);
		var location = TypeLocation(call);
		var constructor = method.Name == KnownNames.RegisterMethod && (!method.IsGenericMethod || method.Parameters.Length == 1);
		if (AnalyzeChain(context, call, implementation, location) || !constructor)
			return;

		AnalyzeConstructor(context, implementation, location);
	}

	private static ITypeSymbol? RegisteredType(IInvocationOperation call) =>
		call.TargetMethod.IsGenericMethod ? call.TargetMethod.TypeArguments[0] : TypeOfArgument(call)?.TypeOperand;

	private static ITypeOfOperation? TypeOfArgument(IInvocationOperation call) =>
		call.Arguments.FirstOrDefault(item => item.Parameter?.Ordinal == 0)?.Value as ITypeOfOperation;

	private static Location TypeLocation(IInvocationOperation call)
	{
		if (call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax name } })
			return name.TypeArgumentList.Arguments[0].GetLocation();

		return TypeOfArgument(call)?.Syntax.GetLocation() ?? call.Syntax.GetLocation();
	}

	private static void AnalyzeConstructor(OperationAnalysisContext context, ITypeSymbol? implementation, Location location)
	{
		if (implementation is not INamedTypeSymbol type || type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
			return;

		var open = type.IsUnboundGenericType;
		if (open)
			type = type.OriginalDefinition;

		if (type.IsAbstract || type.TypeKind == TypeKind.Interface)
		{
			context.ReportDiagnostic(Diagnostic.Create(AbstractImplementation, location, type));
			return;
		}

		IMethodSymbol? constructor = null;
		foreach (var candidate in type.InstanceConstructors)
		{
			if (candidate.DeclaredAccessibility != Accessibility.Public)
				continue;

			if (constructor is not null)
			{
				context.ReportDiagnostic(Diagnostic.Create(MultipleConstructors, location, type));
				return;
			}
			constructor = candidate;
		}

		if (constructor is null)
		{
			context.ReportDiagnostic(Diagnostic.Create(MissingConstructor, location, type));
			return;
		}

		// Closed uses may be generated elsewhere for open registrations or referenced assemblies.
		if (open || !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, context.Compilation.Assembly) ||
		    ContainsTypeParameter(type))
			return;

		var reason = ConstructorGenerator.CanName(type, context.Compilation)
			? ConstructorGenerator.GetFallbackReason(type, constructor, context.Compilation)
			: "the implementation type is inaccessible to generated code";
		if (reason is not null)
			context.ReportDiagnostic(Diagnostic.Create(ReflectionFallback, location, type, reason));
	}

	private static bool ContainsTypeParameter(ITypeSymbol type) => type switch
	{
		ITypeParameterSymbol => true,
		IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
		INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter) ||
			named.ContainingType is not null && ContainsTypeParameter(named.ContainingType),
		_ => false
	};
}
