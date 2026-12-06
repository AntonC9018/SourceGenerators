using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.Text;
using SourceGeneration.Testing;
using Xunit;

namespace Probe;

public sealed class ProbeFixChainTests
{
    private static readonly RoslynTestProject Project = RoslynTestProject.RunningPlatform
        .WithLanguageVersion(LanguageVersion.CSharp12)
        .WithNullable(NullableContextOptions.Enable);

    private readonly TestSpan first = TestSpan.Create("BadName");
    private readonly TestSpan second = TestSpan.Create("BadName");

    [Fact]
    public async Task FixLeavesTheStartReusable()
    {
        var test = TwoFindings()
            .ExpectDiagnostic(ProbeAnalyzer.Rule, first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, second);

        await test
            .Fix(ProbeAnalyzer.Rule).On(first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, second)
            .Fix(ProbeAnalyzer.Rule).On(second)
            .ExpectNoDiagnostics()
            .ExpectCompiles()
            .RunAsync();

        await test
            .Fix(ProbeAnalyzer.Rule).On(second)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, first)
            .RunAsync();
    }

    [Fact]
    public async Task ChainCanContinueInSeveralWays()
    {
        var fixedOnce = TwoFindings().Fix(ProbeAnalyzer.Rule).On(first);

        await fixedOnce.ExpectDiagnostic(ProbeAnalyzer.Rule, second).RunAsync();
        await fixedOnce.Fix(ProbeAnalyzer.Rule).OnSingle().ExpectNoDiagnostics().RunAsync();
    }

    [Fact]
    public async Task NestedSpanGrowsWithItsContents()
    {
        var outer = TestSpan.Create($"namespace A {{ class {first} {{ }} }}");
        var source = TestCode.Create($"{outer} namespace B {{ class {second} {{ }} }}");

        await Create()
            .WithSource(source)
            .Fix(ProbeAnalyzer.Rule).On(first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, second)
            .RunAsync();
    }

    [Theory]
    [InlineData(FixAllScope.Document, false)]
    [InlineData(FixAllScope.Project, true)]
    [InlineData(FixAllScope.Solution, true)]
    public async Task FixAllHonoursItsScope(FixAllScope scope, bool fixesOtherFile)
    {
        var other = TestSpan.Create("BadName");
        var chain = TwoFindings()
            .WithAdditionalSource("Other.cs", TestCode.Create($"namespace C {{ class {other} {{ }} }}"))
            .Fix(ProbeAnalyzer.Rule).OnAll(scope);

        await (fixesOtherFile
            ? chain.ExpectNoDiagnostics()
            : chain.ExpectDiagnostic(ProbeAnalyzer.Rule, other)).RunAsync();
    }

    [Fact]
    public async Task OnEachFixesEveryFinding()
    {
        await TwoFindings().Fix(ProbeAnalyzer.Rule).OnEach().ExpectNoDiagnostics().RunAsync();
    }

    [Fact]
    public async Task OnSingleRejectsSeveralFindings()
    {
        await Fails("Expected a single PROBE001, found 2", TwoFindings().Fix(ProbeAnalyzer.Rule).OnSingle());
    }

    [Fact]
    public async Task FixedSpanCannotBeFixedAgain()
    {
        await Fails(
            "There is no PROBE001 at 'BadName'",
            TwoFindings().Fix(ProbeAnalyzer.Rule).On(first, first));
    }

    [Fact]
    public async Task SpanMustBeInTheSource()
    {
        await Fails(
            "is not in the test source",
            TwoFindings().Fix(ProbeAnalyzer.Rule).On(TestSpan.Create("Elsewhere")));
    }

    [Fact]
    public async Task UnknownKeyListsOfferedFixes()
    {
        await Fails("offered: 'ProbeCodeFix'", TwoFindings().Fix(ProbeAnalyzer.Rule, "Other").On(first));
    }

    [Fact]
    public async Task ExpectedDiagnosticsAreExact()
    {
        await Fails("Mismatch", TwoFindings().Fix(ProbeAnalyzer.Rule).On(first).ExpectNoDiagnostics());
        await Fails("Mismatch", TwoFindings()
            .Fix(ProbeAnalyzer.Rule).On(first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule)
            .ExpectDiagnostic(ProbeAnalyzer.Rule));
        await Fails("Mismatch", TwoFindings()
            .Fix(ProbeAnalyzer.Rule).On(first)
            .ExpectDiagnosticCount(ProbeAnalyzer.Rule, 0));
        await TwoFindings()
            .Fix(ProbeAnalyzer.Rule).On(first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule)
            .RunAsync();
        await TwoFindings().ExpectDiagnosticCount(ProbeAnalyzer.Rule, 2).RunAsync();
    }

    [Fact]
    public async Task ExpectNoFixAcceptsOtherKeysOnly()
    {
        await TwoFindings().ExpectNoFix(ProbeAnalyzer.Rule, first, "Other").RunAsync();
        await Assert.ThrowsAnyAsync<Exception>(
            () => TwoFindings().ExpectNoFix(ProbeAnalyzer.Rule, first).RunAsync());
    }

    [Fact]
    public async Task CompilationIsCheckedOnlyOnRequest()
    {
        var broken = Create()
            .WithSource(TestCode.Create($"class {first} {{ Missing field; }}"))
            .Fix(ProbeAnalyzer.Rule).OnSingle();

        var outcome = await broken.ExpectNoDiagnostics().RunAsync();
        Assert.Equal("CS0246", Assert.Single(outcome.CompilerErrors).Id);
        Assert.Contains("GoodName", outcome.Text);
        Assert.NotNull(await outcome.Document.GetSemanticModelAsync());
        await Fails("CS0246", broken.ExpectCompiles());
    }

    [Fact]
    public async Task ComparesProgramOutput()
    {
        var outcome = await Create()
            .WithSource(TestCode.Create(
                "public class C { public static string Run() => \"same\"; } class BadName { }"))
            .Fix(ProbeAnalyzer.Rule).OnSingle()
            .ExpectSameOutput()
            .RunAsync();
        Assert.Equal("same", outcome.OriginalOutput);

        await Fails("changes the output", Create()
            .WithSource(TestCode.Create(
                "public class C { public static string Run() => "
                + "string.Join(',', System.Linq.Enumerable.Select(typeof(C).Assembly.GetTypes(), type => type.Name)); } "
                + "class BadName { }"))
            .Fix(ProbeAnalyzer.Rule).OnSingle()
            .ExpectSameOutput());
    }

    [Fact]
    public async Task ConfiguredSeverityIsReported()
    {
        await Create()
            .WithEditorConfig("root = true\n[*.cs]\ndotnet_diagnostic.PROBE001.severity = error\n")
            .WithSource(TestCode.Create($"class {first} {{ }}"))
            .ExpectDiagnostic(ProbeAnalyzer.Rule, first, DiagnosticSeverity.Error)
            .RunAsync();
    }

    [Fact]
    public async Task SuppressedFindingIsNotReported()
    {
        await Create()
            .WithSource(TestCode.Create($$"""
                #pragma warning disable PROBE001
                namespace A { class {{first}} { } }
                #pragma warning restore PROBE001
                namespace B { class {{second}} { } }
                """))
            .ExpectDiagnostic(ProbeAnalyzer.Rule, second)
            .RunAsync();
    }

    [Fact]
    public async Task GeneratedFileIsNotReported()
    {
        await new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(Project)
            .WithSource("Form.g.cs", TestCode.Create("class BadName { }"))
            .RunAsync();
    }

    [Theory]
    [InlineData(FixAllScope.Project, false)]
    [InlineData(FixAllScope.Solution, true)]
    public async Task AdditionalProjectIsFixedInSolutionScope(FixAllScope scope, bool fixesOtherProject)
    {
        var other = TestSpan.Create("BadName");
        var chain = TwoFindings()
            .WithAdditionalProject("Other.cs", TestCode.Create($"namespace A {{ class {other} {{ }} }}"))
            .ExpectDiagnostic(ProbeAnalyzer.Rule, first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, second)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, other)
            .Fix(ProbeAnalyzer.Rule).OnAll(scope)
            .ExpectCompiles();

        var outcome = await (fixesOtherProject
            ? chain.ExpectNoDiagnostics()
            : chain.ExpectDiagnostic(ProbeAnalyzer.Rule, other)).RunAsync();

        var name = fixesOtherProject ? "GoodName" : "BadName";
        Assert.Contains(name, await outcome.GetTextAsync("Other.cs"));
    }

    [Fact]
    public async Task ExpectFixesListsAllKeys()
    {
        await TwoFindings().ExpectFixes(ProbeAnalyzer.Rule, first, nameof(ProbeCodeFix)).RunAsync();

        var failure = await Assert.ThrowsAnyAsync<Exception>(
            () => TwoFindings().ExpectFixes(ProbeAnalyzer.Rule, first, "Other").RunAsync());
        Assert.Contains("offered: 'ProbeCodeFix'", failure.Message);
    }

    [Fact]
    public async Task ExpectOutputRunsTheSource()
    {
        var test = Create().WithSource(TestCode.Create(
            "public class C { public static string Run() => \"same\"; } class BadName { }"));

        await test.Fix(ProbeAnalyzer.Rule).OnSingle().ExpectOutput("same").RunAsync();
        await Fails("another output", test.Fix(ProbeAnalyzer.Rule).OnSingle().ExpectOutput("other"));
    }

    [Fact]
    public async Task ReferencesACompiledAssembly()
    {
        var reference = Project.CompileReference("Library", "public class Library { }");

        await new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(Project.WithReference(reference))
            .WithSource(TestCode.Create("class User : Library { }"))
            .RunAsync();
    }

    [Fact]
    public async Task CompilesAnExecutable()
    {
        var program = Project.WithCompilationOptions(
            options => options.WithOutputKind(OutputKind.ConsoleApplication));

        await new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(program)
            .WithSource(TestCode.Create("System.Console.WriteLine();"))
            .RunAsync();
    }

    [Fact]
    public async Task CompilerErrorsFailUnlessAllowed()
    {
        AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier> Broken()
        {
            return new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(Project)
                .WithSource(TestCode.Create("class User : Missing { }"));
        }

        await Assert.ThrowsAnyAsync<Exception>(() => Broken().RunAsync());
        await Broken().AllowCompilerErrors().RunAsync();
    }

    [Fact]
    public async Task PinnedCodeSelectsAFixByKey()
    {
        var fixedCode = "class GoodName" + Environment.NewLine + "{ }";
        var outcome = await Create()
            .WithSource(TestCode.Create($"class {first} {{ }}"))
            .ExpectDiagnostic(ProbeAnalyzer.Rule, first)
            .WithFixedCode(fixedCode, nameof(ProbeCodeFix))
            .RunAsync();

        Assert.Equal(fixedCode, outcome.Text);
    }

    [Fact]
    public async Task FixAllUsesProviderOfferingTheSelectedKey()
    {
        var outcome = await new CodeFixTestBuilder<ProbeAnalyzer, NoOpCodeFix, DefaultVerifier>(Project)
            .WithAdditionalCodeFixes(new ProbeCodeFix())
            .WithSource(TestCode.Create($$"""
                namespace A { class {{first}} { } }
                namespace B { class {{second}} { } }
                """))
            .Fix(ProbeAnalyzer.Rule, nameof(ProbeCodeFix)).OnAll(FixAllScope.Document)
            .ExpectNoDiagnostics()
            .RunAsync();

        Assert.DoesNotContain("BadName", outcome.Text);

        var defaultKey = await new CodeFixTestBuilder<ProbeAnalyzer, NoOpCodeFix, DefaultVerifier>(Project)
            .WithAdditionalCodeFixes(new ProbeCodeFix())
            .WithSource(TestCode.Create($"namespace A {{ class {first} {{ }} }}"))
            .Fix(ProbeAnalyzer.Rule).OnAll(FixAllScope.Document)
            .ExpectNoDiagnostics()
            .RunAsync();

        Assert.DoesNotContain("BadName", defaultKey.Text);
    }

    [Fact]
    public async Task LocatedExpectationReservesExactSpanOnly()
    {
        var inner = TestSpan.Create("Foo");
        await new AnalyzerTestBuilder<SameStartAnalyzer, DefaultVerifier>(Project)
            .WithSource(TestCode.Create($$"""
                class C
                {
                    static void Foo() { }
                    static void M() => {{inner}}();
                }
                """))
            .ExpectDiagnostic(SameStartAnalyzer.Rule, inner)
            .ExpectDiagnostic(SameStartAnalyzer.Rule)
            .RunAsync();
    }

    [Fact]
    public async Task AnywhereExpectationsMatchExplicitSeveritiesFirst()
    {
        await new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(Project)
            .WithSource("Warn.cs", "class BadName { }")
            .WithAdditionalSource("Err.cs", "namespace N { class BadName { } }")
            .WithEditorConfig("root = true\n[Warn.cs]\ndotnet_diagnostic.PROBE001.severity = warning\n[Err.cs]\ndotnet_diagnostic.PROBE001.severity = error\n")
            .ExpectDiagnostic(ProbeAnalyzer.Rule, DiagnosticSeverity.Error)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, DiagnosticSeverity.Warning)
            .RunAsync();
    }

    [Fact]
    public async Task OnEachFixesMoreThanFiftyIndependentFindings()
    {
        var source = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 55).Select(index => $"namespace N{index} {{ class BadName {{ }} }}"));

        var outcome = await Create()
            .WithSource(source)
            .Fix(ProbeAnalyzer.Rule).OnEach()
            .ExpectNoDiagnostics()
            .ExpectCompiles()
            .RunAsync();

        Assert.DoesNotContain("BadName", outcome.Text);
    }

    [Fact]
    public async Task FixAddingDocumentRetainsNewDocumentForLaterChecks()
    {
        var outcome = await new CodeFixTestBuilder<ProbeAnalyzer, AddHelperCodeFix, DefaultVerifier>(Project)
            .WithSource(TestCode.Create($"class {first} {{ }}"))
            .Fix(ProbeAnalyzer.Rule, nameof(AddHelperCodeFix)).OnSingle()
            .ExpectCompiles()
            .ExpectNoDiagnostics()
            .RunAsync();

        Assert.Contains("class AddedHelper", await outcome.GetTextAsync("Helper.cs"));
    }

    [Fact]
    public async Task SameFilePathInSeparateProjectsTracksEachProjectIndependently()
    {
        var outcome = await Create()
            .WithSource("/Shared.cs", TestCode.Create($"class {first} {{ }}"))
            .WithAdditionalProject("/Shared.cs", TestCode.Create($"class {second} {{ }}"))
            .ExpectDiagnostic(ProbeAnalyzer.Rule, first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, second)
            .Fix(ProbeAnalyzer.Rule).On(first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule, second)
            .Fix(ProbeAnalyzer.Rule).On(second)
            .ExpectNoDiagnostics()
            .ExpectCompiles()
            .RunAsync();

        Assert.Contains("GoodName", outcome.Text);
    }

    [Fact]
    public async Task AdditionalProjectsWithSameFilenameStayIsolated()
    {
        await new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(Project)
            .WithSource("Main.cs", "class MainType { }")
            .WithAdditionalProject("A/Common.cs", "class C { }")
            .WithAdditionalProject("B/Common.cs", "class C { }")
            .ExpectCompiles()
            .RunAsync();
    }

    [Fact]
    public async Task GetTextAsyncFindsUnrootedMainSource()
    {
        var outcome = await new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(Project)
            .WithSource("Main.cs", "class MainType { }")
            .RunAsync();

        Assert.Equal("class MainType { }", await outcome.GetTextAsync("Main.cs"));
    }

    [Fact]
    public async Task ExpectOutputExecutesCodeUsingCompiledReference()
    {
        var library = Project.CompileReference(
            "CompiledLib",
            "public static class Greeter { public static string Hello() => \"from-lib\"; }");

        await Create()
            .InProject(Project.WithReference(library))
            .WithSource("public class C { public static string Run() => Greeter.Hello(); } class BadName { }")
            .ExpectOutput("from-lib")
            .Fix(ProbeAnalyzer.Rule).OnSingle()
            .ExpectSameOutput()
            .RunAsync();
    }

    [Fact]
    public async Task ExpectCompilesReportsCs8762NullabilityWarning()
    {
        const string source = """
            using System.Diagnostics.CodeAnalysis;
            class C
            {
                static bool TryGet([NotNullWhen(true)] out string? value)
                {
                    value = null;
                    return true;
                }
            }
            class BadName { }
            """;

        var outcome = await Create()
            .WithSource(source)
            .Fix(ProbeAnalyzer.Rule).OnSingle()
            .RunAsync();
        Assert.Contains(outcome.CompilerErrors, diagnostic => diagnostic.Id == "CS8762");
        await Fails("CS8762", Create().WithSource(source).Fix(ProbeAnalyzer.Rule).OnSingle().ExpectCompiles());
    }

    [Fact]
    public async Task FixAllRejectsUnofferedKey()
    {
        await Fails(
            "offered: 'ProbeCodeFix'",
            TwoFindings().Fix(ProbeAnalyzer.Rule, "UnknownKey").OnAll(FixAllScope.Document));
    }

    [Fact]
    public async Task OutcomeIncludesAdditionalProjectCompilerErrors()
    {
        var outcome = await new AnalyzerTestBuilder<ProbeAnalyzer, DefaultVerifier>(Project)
            .AllowCompilerErrors()
            .WithSource("class Ok { }")
            .WithAdditionalProject("Broken.cs", "class Broken : MissingType { }")
            .RunAsync();

        Assert.Contains(outcome.CompilerErrors, diagnostic => diagnostic.Id == "CS0246");
    }

    [Fact]
    public async Task FixAllHandlesProjectLevelDiagnosticAlongsideSourceFinding()
    {
        await new CodeFixTestBuilder<ProjectLevelAnalyzer, ProbeCodeFix, DefaultVerifier>(Project)
            .WithAdditionalAnalyzers(new ProbeAnalyzer())
            .WithSource(TestCode.Create($"class {first} {{ }}"))
            .Fix(ProbeAnalyzer.Rule).OnAll(FixAllScope.Document)
            .ExpectDiagnostic(ProjectLevelAnalyzer.Rule)
            .RunAsync();
    }

    [Fact]
    public async Task FixRemovingAdditionalSourceDropsFileAndInvalidatesItsSpans()
    {
        var extra = TestSpan.Create("Extra");
        var outcome = await new CodeFixTestBuilder<ProbeAnalyzer, RemoveAdditionalCodeFix, DefaultVerifier>(Project)
            .WithSource(TestCode.Create($"class {first} {{ }}"))
            .WithAdditionalSource("Extra.cs", TestCode.Create($"class {extra} {{ }}"))
            .Fix(ProbeAnalyzer.Rule, nameof(RemoveAdditionalCodeFix)).OnSingle()
            .ExpectNoDiagnostics()
            .ExpectCompiles()
            .RunAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => outcome.GetTextAsync("Extra.cs"));
    }

    [Fact]
    public async Task GetTextAsyncDisambiguatesDuplicatePathsByProjectName()
    {
        var outcome = await Create()
            .WithSource("/Shared.cs", TestCode.Create($"class {first} {{ }}"))
            .WithAdditionalProject("/Shared.cs", TestCode.Create($"class {second} {{ }}"))
            .Fix(ProbeAnalyzer.Rule).On(first)
            .RunAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => outcome.GetTextAsync("/Shared.cs"));
        Assert.Contains("GoodName", await outcome.GetTextAsync("TestProject", "/Shared.cs"));
        Assert.Contains("BadName", await outcome.GetTextAsync("Shared", "/Shared.cs"));
    }

    [Fact]
    public async Task GroupedNestedFixActionsCanBeSelectedByKey()
    {
        var outcome = await new CodeFixTestBuilder<ProbeAnalyzer, GroupedCodeFix, DefaultVerifier>(Project)
            .WithSource(TestCode.Create($"class {first} {{ }}"))
            .ExpectFixes(ProbeAnalyzer.Rule, first, "Grouped.Rename")
            .Fix(ProbeAnalyzer.Rule, "Grouped.Rename").On(first)
            .ExpectNoDiagnostics()
            .RunAsync();

        Assert.Contains("GoodName", outcome.Text);
    }

    [Fact]
    public async Task ExpectOutputExecutesCodeUsingFileBackedReference()
    {
        var directory = Path.Combine(Path.GetTempPath(), "roslyn-testing-ref-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var dllPath = Path.Combine(directory, "ExternalFileLib.dll");
            var tree = CSharpSyntaxTree.ParseText("public static class FileGreeter { public static string Hello() => \"from-disk\"; }");
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path));
            var compilation = CSharpCompilation.Create(
                "ExternalFileLib",
                [tree],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            Assert.True(compilation.Emit(dllPath).Success);

            await Create()
                .InProject(Project.WithReference(MetadataReference.CreateFromFile(dllPath)))
                .WithSource("public class C { public static string Run() => FileGreeter.Hello(); } class BadName { }")
                .ExpectOutput("from-disk")
                .Fix(ProbeAnalyzer.Rule).OnSingle()
                .ExpectSameOutput()
                .RunAsync();
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public async Task FixChangingProjectOptionsThrowsNotSupported()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            new CodeFixTestBuilder<ProbeAnalyzer, MutateOptionsCodeFix, DefaultVerifier>(Project)
                .WithSource(TestCode.Create($"class {first} {{ }}"))
                .Fix(ProbeAnalyzer.Rule, nameof(MutateOptionsCodeFix)).OnSingle()
                .RunAsync());
    }

    private sealed class NoOpCodeFix : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => [ProbeAnalyzer.Rule.Id];

        public override FixAllProvider? GetFixAllProvider() => null;

        public override Task RegisterCodeFixesAsync(CodeFixContext context) => Task.CompletedTask;
    }

#pragma warning disable RS1036, RS2008
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class SameStartAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new(
            "SAME001", "Same start", "Same start", "Test", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(
                syntaxContext =>
                {
                    var invocation = (InvocationExpressionSyntax)syntaxContext.Node;
                    syntaxContext.ReportDiagnostic(Diagnostic.Create(Rule, invocation.Expression.GetLocation()));
                    syntaxContext.ReportDiagnostic(Diagnostic.Create(Rule, invocation.GetLocation()));
                },
                SyntaxKind.InvocationExpression);
        }
    }
#pragma warning restore RS1036, RS2008

    private sealed class AddHelperCodeFix : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => [ProbeAnalyzer.Rule.Id];

        public override FixAllProvider? GetFixAllProvider() => null;

        public override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Add helper",
                    cancellationToken => AddHelperAsync(context.Document, cancellationToken),
                    nameof(AddHelperCodeFix)),
                context.Diagnostics[0]);
            return Task.CompletedTask;
        }

        private static async Task<Solution> AddHelperAsync(Document document, CancellationToken cancellationToken)
        {
            var text = (await document.GetTextAsync(cancellationToken)).ToString();
            var updated = document.WithText(SourceText.From(text.Replace("BadName", "GoodName") + " class Use : AddedHelper { }"));
            return updated.Project.AddDocument("Helper.cs", "class AddedHelper { }", filePath: "/Helper.cs").Project.Solution;
        }
    }

#pragma warning disable RS1036, RS2008
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class ProjectLevelAnalyzer : DiagnosticAnalyzer
    {
        public static readonly DiagnosticDescriptor Rule = new(
            "PROJ001",
            "Project diagnostic",
            "Project diagnostic",
            "Test",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true,
            customTags: WellKnownDiagnosticTags.CompilationEnd);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterCompilationAction(compilationContext =>
                compilationContext.ReportDiagnostic(Diagnostic.Create(Rule, Location.None)));
        }
    }
#pragma warning restore RS1036, RS2008

    private sealed class RemoveAdditionalCodeFix : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => [ProbeAnalyzer.Rule.Id];

        public override FixAllProvider? GetFixAllProvider() => null;

        public override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Remove extra",
                    cancellationToken => RemoveExtraAsync(context.Document, cancellationToken),
                    nameof(RemoveAdditionalCodeFix)),
                context.Diagnostics[0]);
            return Task.CompletedTask;
        }

        private static async Task<Solution> RemoveExtraAsync(Document document, CancellationToken cancellationToken)
        {
            var text = (await document.GetTextAsync(cancellationToken)).ToString();
            var updated = document.WithText(SourceText.From(text.Replace("BadName", "GoodName")));
            var extra = updated.Project.Documents.Single(candidate => candidate.FilePath == "/Extra.cs");
            return updated.Project.RemoveDocument(extra.Id).Solution;
        }
    }

    private sealed class GroupedCodeFix : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => [ProbeAnalyzer.Rule.Id];

        public override FixAllProvider? GetFixAllProvider() => null;

        public override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            var child = CodeAction.Create(
                "Rename",
                async cancellationToken =>
                {
                    var text = (await context.Document.GetTextAsync(cancellationToken)).ToString();
                    return context.Document.WithText(SourceText.From(text.Replace("BadName", "GoodName")));
                },
                "Grouped.Rename");
            var group = CodeAction.Create("Group", [child], isInlinable: false);
            context.RegisterCodeFix(group, context.Diagnostics[0]);
            return Task.CompletedTask;
        }
    }

    private sealed class MutateOptionsCodeFix : CodeFixProvider
    {
        public override ImmutableArray<string> FixableDiagnosticIds => [ProbeAnalyzer.Rule.Id];

        public override FixAllProvider? GetFixAllProvider() => null;

        public override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    "Mutate options",
                    cancellationToken => Task.FromResult(
                        context.Document.Project.Solution.WithProjectCompilationOptions(
                            context.Document.Project.Id,
                            context.Document.Project.CompilationOptions!.WithGeneralDiagnosticOption(ReportDiagnostic.Error))),
                    nameof(MutateOptionsCodeFix)),
                context.Diagnostics[0]);
            return Task.CompletedTask;
        }
    }

    private static CodeFixTestBuilder<ProbeAnalyzer, ProbeCodeFix, DefaultVerifier> Create()
    {
        return new CodeFixTestBuilder<ProbeAnalyzer, ProbeCodeFix, DefaultVerifier>(Project);
    }

    private CodeFixTestBuilder<ProbeAnalyzer, ProbeCodeFix, DefaultVerifier> TwoFindings()
    {
        return Create().WithSource(TestCode.Create($$"""
            namespace A { class {{first}} { } }
            namespace B { class {{second}} { } }
            """));
    }

    private static async Task Fails(string message, CodeFixChain<DefaultVerifier> chain)
    {
        var failure = await Assert.ThrowsAnyAsync<Exception>(chain.RunAsync);
        Assert.Contains(message, failure.Message);
    }
}
