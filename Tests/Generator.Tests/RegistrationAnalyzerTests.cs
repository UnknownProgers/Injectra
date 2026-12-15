using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Injectra.Generator.Tests;

public sealed class RegistrationAnalyzerTests
{
	[Theory]
	[InlineData("class Service { private Service() {} }", "Service", "INJ001")]
	[InlineData("class Service { public Service() {} public Service(int n) {} }", "Service", "INJ002")]
	[InlineData("interface Service;", "Service", "INJ003")]
	[InlineData("abstract class Service;", "Service", "INJ003")]
	[InlineData("interface Service<T>;", "typeof(Service<>)", "INJ003")]
	[InlineData("class Service<T> { internal Service() {} }", "typeof(Service<>)", "INJ001")]
	public async Task ReportsWarningOnImplementation(string declaration, string target, string id)
	{
		var registration = target.StartsWith("typeof", StringComparison.Ordinal)
			? $"builder.Register(lifetime: Lifetime.Transient, implementationType: {target});"
			: $"builder.Register<{target}>(Lifetime.Singleton);";
		var diagnostic = Assert.Single(await Analyze(declaration, registration));
		Assert.Equal(id, diagnostic.Id);
		Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
		Assert.Equal(target, diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
	}

	[Fact]
	public async Task SkipsOpenGenericAndExternalRegistrationsWithUnknownActivation()
	{
		var diagnostics = await Analyze("class Service<T>;", """
			builder.Register(typeof(Service<>), Lifetime.Transient);
			builder.Register<Service<T[]>>(Lifetime.Transient);
			builder.Register<object>(Lifetime.Transient);
			""");
		Assert.Empty(diagnostics);
	}

	[Theory]
	[InlineData("partial class Service;", "implicit")]
	[InlineData("class Service { public required string Name { get; init; } }", "required")]
	[InlineData("class Service { public Service(ref int value) {} }", "parameter")]
	[InlineData("class Service { [System.Obsolete(\"old\", true)] public Service() {} }", "obsolete")]
	[InlineData("file class Service;", "inaccessible")]
	public async Task ReflectionInfoExplainsWhyGenerationWasSkipped(string declaration, string reason)
	{
		var result = ConstructorGeneratorTests.Generate(
			$$"""
			using Injectra;
			{{declaration}}
			static class Entry
			{
				public static void Register(ContainerBuilder builder) => builder.Register<Service>(Lifetime.Singleton);
			}
			""");
		Assert.Empty(result.Source);
		var diagnostics = await result.Compilation.WithAnalyzers([new RegistrationAnalyzer()]).GetAnalyzerDiagnosticsAsync();
		var diagnostic = Assert.Single(diagnostics);
		Assert.Equal("INJ004", diagnostic.Id);
		Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
		Assert.Contains(reason, diagnostic.GetMessage());
		Assert.Equal("Service", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
	}

	[Fact]
	public async Task ExplicitPartialConstructorUsesGeneratedCodeWithoutReflectionInfo()
	{
		var result = ConstructorGeneratorTests.Generate(
			"""
			using Injectra;
			partial class Service { public Service() {} }
			static class Entry
			{
				public static void Register(ContainerBuilder builder) => builder.Register(typeof(Service), Lifetime.Singleton);
			}
			""");
		Assert.Contains("new global::Service()", result.Source);
		var diagnostics = await result.Compilation.WithAnalyzers([new RegistrationAnalyzer()]).GetAnalyzerDiagnosticsAsync();
		Assert.Empty(diagnostics);
	}

	[Fact]
	public async Task SkipsFactoriesInstancesAndUnknownImplementations()
	{
		var diagnostics = await Analyze(
			"""
			interface IService;
			class Service : IService;
			class Other { public void Register<T>(Lifetime lifetime) {} }
			""",
			"""
			builder.Register<IService>(_ => new Service(), Lifetime.Singleton);
			builder.RegisterInstance<IService>(new Service());
			builder.Register<Service>(Lifetime.Singleton).As<IService>();
			builder.Register(runtimeType, Lifetime.Transient);
			builder.Register<T>(Lifetime.Transient);
			new Other().Register<IService>(Lifetime.Singleton);
			""");
		Assert.Empty(diagnostics);
	}

	[Fact]
	public async Task CountsConstructorsAcrossPartialDeclarations()
	{
		var diagnostics = await Analyze(
			"""
			partial class Service { private Service() {} }
			partial class Service { public Service(int value) {} }
			""",
			"builder.Register<Service>(Lifetime.Transient);");
		Assert.Empty(diagnostics);
	}

	private static async Task<Diagnostic[]> Analyze(string declarations, string body)
	{
		var source = $$"""
			using Injectra;
			{{declarations}}
			static class Entry
			{
				public static void Register<T>(ContainerBuilder builder, System.Type runtimeType) where T : class
				{
					{{body}}
				}
			}
			""";
		var compilation = CSharpCompilation.Create("AnalyzerTests", [CSharpSyntaxTree.ParseText(source)], ConstructorGeneratorTests.References,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		Assert.DoesNotContain(compilation.GetDiagnostics(), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
		var diagnostics = await compilation.WithAnalyzers([new RegistrationAnalyzer()]).GetAnalyzerDiagnosticsAsync();
		return diagnostics.ToArray();
	}
}
