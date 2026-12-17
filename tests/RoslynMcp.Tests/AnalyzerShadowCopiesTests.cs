using System.Collections.Immutable;
using System.Reflection;
using System.Security;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using RoslynMcp.ServiceLayer;

namespace RoslynMcp.Tests;

public sealed class AnalyzerShadowCopiesTests
{
    [Fact]
    public async Task Workspace_loads_analyzer_and_code_fix_from_shadow_copy_while_source_dll_can_be_replaced()
    {
        string root = Path.Combine(Path.GetTempPath(), $"roslyn-analyzer-shadow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        string projectPath = Path.Combine(root, "AnalyzerHost.csproj");
        try
        {
            string sourceAssembly = CreateAnalyzerProject(root, projectPath);
            byte[] replacement = File.ReadAllBytes(sourceAssembly);
            await MsBuildWorkspaceHost.WarmAsync(projectPath);
            await AssertAnalyzerAndCodeFixLoadedAsync(projectPath, sourceAssembly);
            AssertSourceAssemblyCanBeReplaced(sourceAssembly, replacement);
        }
        finally
        {
            MsBuildWorkspaceHost.Invalidate(projectPath);
            TryDeleteDirectory(root);
        }
    }

    [Fact]
    public async Task Shadowing_analyzers_does_not_rewrite_the_project_file()
    {
        string root = Path.Combine(Path.GetTempPath(), $"roslyn-analyzer-shadow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        string projectPath = Path.Combine(root, "AnalyzerHost.csproj");
        try
        {
            CreateAnalyzerProject(root, projectPath);
            byte[] before = File.ReadAllBytes(projectPath);

            await MsBuildWorkspaceHost.WarmAsync(projectPath);

            Assert.Equal(before, File.ReadAllBytes(projectPath));
        }
        finally
        {
            MsBuildWorkspaceHost.Invalidate(projectPath);
            TryDeleteDirectory(root);
        }
    }

    private static string CreateAnalyzerProject(string root, string projectPath)
    {
        string sourceDirectory = Path.Combine(root, "source");
        Directory.CreateDirectory(sourceDirectory);
        foreach (string source in Directory.EnumerateFiles(AppContext.BaseDirectory))
        {
            File.Copy(source, Path.Combine(sourceDirectory, Path.GetFileName(source)));
        }

        string sourceAssembly = Path.Combine(sourceDirectory, Path.GetFileName(typeof(AnalyzerShadowCopiesTests).Assembly.Location));
        File.WriteAllText(Path.Combine(root, "Program.cs"), "namespace ShadowCopyHost; public sealed class ProgramType { }");
        File.WriteAllText(projectPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="Program.cs" />
              </ItemGroup>
              <ItemGroup>
                <Analyzer Include="{SecurityElement.Escape(sourceAssembly)}" />
              </ItemGroup>
            </Project>
            """);
        return sourceAssembly;
    }

    private static async Task AssertAnalyzerAndCodeFixLoadedAsync(string projectPath, string sourceAssembly)
    {
        await MsBuildWorkspaceHost.RunAsync(
            projectPath,
            async (workspace, solution, cancellationToken) =>
            {
                Project project = Assert.Single(solution.Projects);
                AnalyzerFileReference analyzerReference = Assert.IsType<AnalyzerFileReference>(Assert.Single(
                    project.AnalyzerReferences,
                    reference => string.Equals(Path.GetFileName(reference.FullPath), Path.GetFileName(sourceAssembly), StringComparison.OrdinalIgnoreCase)));
                Assert.NotEqual(sourceAssembly, analyzerReference.FullPath);
                ImmutableArray<DiagnosticAnalyzer> analyzers = analyzerReference.GetAnalyzers(LanguageNames.CSharp);
                DiagnosticAnalyzer analyzer = Assert.Single(analyzers);
                Assert.Equal(typeof(ShadowCopyTestAnalyzer).FullName, analyzer.GetType().FullName);
                Assembly loadedAssembly = analyzer.GetType().Assembly;
                Assert.NotEqual(sourceAssembly, loadedAssembly.Location);
                Type codeFixType = Assert.Single(loadedAssembly.GetTypes(), type =>
                    typeof(CodeFixProvider).IsAssignableFrom(type) && type.FullName == typeof(ShadowCopyTestCodeFixProvider).FullName);
                Assert.IsAssignableFrom<CodeFixProvider>(Activator.CreateInstance(codeFixType));
                Assert.Contains(analyzerReference.GetGenerators(LanguageNames.CSharp), generator =>
                    generator.GetType().FullName == typeof(ShadowCopyTestGenerator).FullName);
                IEnumerable<SourceGeneratedDocument> generated = await project.GetSourceGeneratedDocumentsAsync(cancellationToken);
                Assert.Contains(generated, document => document.Name == "ShadowCopyGenerated.g.cs");
                return true;
            });
    }

    private static void AssertSourceAssemblyCanBeReplaced(string sourceAssembly, byte[] replacement)
    {
        string backup = sourceAssembly + ".original";
        File.Move(sourceAssembly, backup);
        try
        {
            File.WriteAllBytes(sourceAssembly, replacement);
            Assert.Equal(replacement, File.ReadAllBytes(sourceAssembly));
        }
        finally
        {
            File.Delete(sourceAssembly);
            File.Move(backup, sourceAssembly);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class ShadowCopyTestAnalyzer : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Rule = new(
            "TEST0001", "Shadow copy test", "Shadow copy test", "Testing", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
        }
    }

    public sealed class ShadowCopyTestCodeFixProvider : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => ["TEST0001"];

        public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

        public override Task RegisterCodeFixesAsync(CodeFixContext context) => Task.CompletedTask;
    }

    [Generator]
    public sealed class ShadowCopyTestGenerator : ISourceGenerator
    {
        public void Initialize(GeneratorInitializationContext context)
        {
        }

        public void Execute(GeneratorExecutionContext context) => context.AddSource(
            "ShadowCopyGenerated.g.cs",
            Microsoft.CodeAnalysis.Text.SourceText.From(
                "namespace ShadowCopyGenerated; public sealed class GeneratedType { }",
                System.Text.Encoding.UTF8));
    }
}
