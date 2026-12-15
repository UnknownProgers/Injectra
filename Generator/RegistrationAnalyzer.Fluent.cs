using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Injectra.Generator;

public sealed partial class RegistrationAnalyzer
{
	private static readonly DiagnosticDescriptor InvalidGenericContract = new(
		"INJ005", "Invalid open generic contract", "'{0}' must expose an open generic contract with matching type parameters in the same order",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor TransientNonLazy = new(
		"INJ006", "Transient registration cannot be eager", "NonLazy requires a singleton registration",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor DuplicateContract = new(
		"INJ007", "Duplicate service contract", "Contract '{0}' is already exposed by this registration",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor ReservedResolver = new(
		"INJ008", "Reserved resolver contract", "IResolver is provided by the container and cannot be registered explicitly",
		Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

	private static bool AnalyzeChain(OperationAnalysisContext context, IInvocationOperation registration, ITypeSymbol? implementation,
		Location location)
	{
		var core = registration.TargetMethod.ContainingAssembly;
		var resolver = core.GetTypeByMetadataName(KnownNames.Resolver);
		var open = implementation is INamedTypeSymbol { IsUnboundGenericType: true };
		var definition = (implementation as INamedTypeSymbol)?.OriginalDefinition;
		HashSet<ITypeSymbol>? contracts = null;
		var current = registration;
		var explicitContract = false;
		var reserved = false;
		while (current.Parent is IInvocationOperation next && next.Instance == current &&
		       SymbolEqualityComparer.Default.Equals(next.TargetMethod.ContainingType, registration.TargetMethod.ReturnType))
		{
			current = next;
			var member = next.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }
				? access.Name.GetLocation()
				: next.Syntax.GetLocation();
			switch (next.TargetMethod.Name)
			{
				case KnownNames.NonLazyMethod:
					if (IsTransient(registration))
						context.ReportDiagnostic(Diagnostic.Create(TransientNonLazy, member));
					break;
				case KnownNames.AsSelfMethod:
					explicitContract = true;
					CheckContract(implementation, member);
					break;
				case KnownNames.AsMethod:
					explicitContract = true;
					CheckContract(RegisteredType(next), TypeLocation(next));
					break;
				case KnownNames.AsImplementedInterfacesMethod:
					if (implementation is not INamedTypeSymbol named)
						break;
					foreach (var contract in (open ? named.OriginalDefinition : named).AllInterfaces)
					{
						explicitContract = true;
						CheckContract(open && contract.IsGenericType ? contract.ConstructUnboundGenericType() : contract, member);
					}
					break;
			}
		}

		if (!explicitContract && resolver is not null && SymbolEqualityComparer.Default.Equals(implementation, resolver) &&
		    current.Parent is IExpressionStatementOperation)
		{
			context.ReportDiagnostic(Diagnostic.Create(ReservedResolver, location));
			return true;
		}
		return reserved;

		void CheckContract(ITypeSymbol? contract, Location target)
		{
			if (contract is null || contract.TypeKind == TypeKind.Error)
				return;
			if (SymbolEqualityComparer.Default.Equals(contract, resolver))
			{
				reserved = true;
				context.ReportDiagnostic(Diagnostic.Create(ReservedResolver, target));
			}
			else if (open && contract.TypeKind != TypeKind.TypeParameter && definition is not null &&
			         definition.ContainingType is not { IsGenericType: true } &&
			         (contract is not INamedTypeSymbol { IsUnboundGenericType: true } generic ||
			          !GenericConstructorDiscovery.Matches(definition, generic.OriginalDefinition)))
				context.ReportDiagnostic(Diagnostic.Create(InvalidGenericContract, target, implementation));
			else if (!(contracts ??= new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)).Add(contract))
				context.ReportDiagnostic(Diagnostic.Create(DuplicateContract, target, contract));
		}
	}

	private static bool IsTransient(IInvocationOperation registration)
	{
		var lifetime = registration.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == "lifetime");
		return lifetime?.Value.ConstantValue is { HasValue: true, Value: { } value } &&
			lifetime.Parameter!.Type.GetMembers("Transient").OfType<IFieldSymbol>().Any(field => value.Equals(field.ConstantValue));
	}
}
