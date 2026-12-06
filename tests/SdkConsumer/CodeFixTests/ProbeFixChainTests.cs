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
        await TwoFindings()
            .Fix(ProbeAnalyzer.Rule).On(first)
            .ExpectDiagnostic(ProbeAnalyzer.Rule)
            .RunAsync();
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

    [Fact]
    public async Task PinnedCodeSelectsAFixByKey()
    {
        await Create()
            .WithSource(TestCode.Create($"class {first} {{ }}"))
            .ExpectDiagnostic(ProbeAnalyzer.Rule, first)
            .WithFixedCode("class GoodName" + Environment.NewLine + "{ }", nameof(ProbeCodeFix))
            .RunAsync();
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
