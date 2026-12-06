using System;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;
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
