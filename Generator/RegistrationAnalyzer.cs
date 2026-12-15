using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Injectra.Generator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RegistrationAnalyzer : DiagnosticAnalyzer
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

	public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
		[MissingConstructor, MultipleConstructors, AbstractImplementation];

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
		if (method.Name != KnownNames.RegisterMethod || assembly?.Name != KnownNames.CoreAssembly ||
		    !SymbolEqualityComparer.Default.Equals(method.ContainingType, assembly.GetTypeByMetadataName(KnownNames.ContainerBuilder)))
			return;

		ITypeSymbol? implementation;
		var location = call.Syntax.GetLocation();
		if (method.IsGenericMethod)
		{
			if (method.Parameters.Length != 1)
				return;

			implementation = method.TypeArguments[0];
			if (call.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax name } })
				location = name.TypeArgumentList.Arguments[0].GetLocation();
		}
		else
		{
			var argument = call.Arguments.FirstOrDefault(item => item.Parameter?.Ordinal == 0);
			if (argument?.Value is not ITypeOfOperation typeOf)
				return;

			implementation = typeOf.TypeOperand;
			location = typeOf.Syntax.GetLocation();
		}

		if (implementation is not INamedTypeSymbol type || type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
			return;

		if (type.IsUnboundGenericType)
			type = type.OriginalDefinition;

		var rule = type.IsAbstract || type.TypeKind == TypeKind.Interface
			? AbstractImplementation
			: type.InstanceConstructors.Count(ctor => ctor.DeclaredAccessibility == Accessibility.Public) switch
			{
				0 => MissingConstructor,
				1 => null,
				_ => MultipleConstructors
			};
		if (rule is not null)
			context.ReportDiagnostic(Diagnostic.Create(rule, location, type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)));
	}
}
