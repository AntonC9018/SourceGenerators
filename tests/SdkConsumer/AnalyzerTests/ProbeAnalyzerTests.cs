using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Testing;
using SourceGeneration.Testing;
using Xunit;

namespace Probe;

public sealed class ProbeAnalyzerTests
{
    [Fact]
    public async Task ReportsDiagnostic()
    {
        var caseNumber = 1;
        var source = TestCode.Create(
            $"// Case {caseNumber}\nclass {InterpolateDiagnostic("BadName", ProbeAnalyzer.Rule)} {{ }}");

        await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithSource(source)
            .RunAsync();
    }

    [Fact]
    public async Task ChecksExplicitSeverity()
    {
        var expected = new DiagnosticExpectation(
            ProbeAnalyzer.Rule.Id,
            DiagnosticSeverity.Warning);
        var source = TestCode.Create(
            $"class {InterpolateDiagnostic("BadName", expected)} {{ }}");

        await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithSource(source)
            .RunAsync();
    }

    [Fact]
    public async Task AcceptsPlainSource()
    {
        var source = TestCode.Create("class GoodName { }");

        await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithSource(source)
            .RunAsync();
    }

    [Fact]
    public async Task CombinesRuleAndSeverityMarkers()
    {
        var expected = new DiagnosticExpectation(
            ProbeAnalyzer.Rule.Id,
            DiagnosticSeverity.Warning);
        var source = TestCode.Create($$"""
            namespace A { class {{InterpolateDiagnostic("BadName", ProbeAnalyzer.Rule)}} { } }
            namespace B { class {{InterpolateDiagnostic("BadName", expected)}} { } }
            """);

        await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithSource(source)
            .RunAsync();
    }

    [Fact]
    public async Task PassesThroughSeparateDiagnosticExpectation()
    {
        var source = TestCode.Create("class BadName { }");
        var expected = new DiagnosticResult(
            ProbeAnalyzer.Rule.Id,
            DiagnosticSeverity.Warning).WithSpan(1, 7, 1, 14);

        await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithSource(source)
            .ExpectDiagnostic(expected)
            .RunAsync();
    }

    [Fact]
    public async Task SuppressesPrimaryAnalyzerWithTypedSeverity()
    {
        await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithSeverity(ReportDiagnostic.Suppress)
            .WithSource("class BadName { }")
            .RunAsync();
    }

    [Fact]
    public async Task ElevatesRuleSeverityAndSuppliesOptionsAndBuildProperties()
    {
        var name = TestSpan.Create("BadName");
        var outcome = await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithEditorConfig("root = true\n[*.cs]\nindent_style = space\n")
            .WithSeverity(ProbeAnalyzer.Rule, ReportDiagnostic.Error)
            .WithOption("indent_size", "2")
            .WithOption(ProbeAnalyzer.Rule, "mode", "strict")
            .WithGlobalConfig("is_global = true\nbuild_property.Existing = keep\n[/0/Test0.cs]\nfile_only = kept\n")
            .WithBuildProperty("CustomFlag", "enabled")
            .WithSource($"class {name} {{ }}")
            .ExpectDiagnostic(ProbeAnalyzer.Rule, name, DiagnosticSeverity.Error)
            .RunAsync();

        var provider = outcome.Document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider;
        var treeOptions = provider.GetOptions((await outcome.Document.GetSyntaxTreeAsync())!);
        Assert.True(treeOptions.TryGetValue("indent_style", out var indentStyle));
        Assert.Equal("space", indentStyle);
        Assert.True(treeOptions.TryGetValue("indent_size", out var indentSize));
        Assert.Equal("2", indentSize);
        Assert.True(treeOptions.TryGetValue($"dotnet_code_quality.{ProbeAnalyzer.Rule.Id}.mode", out var mode));
        Assert.Equal("strict", mode);
        Assert.True(treeOptions.TryGetValue("file_only", out var fileOnly));
        Assert.Equal("kept", fileOnly);
        Assert.True(provider.GlobalOptions.TryGetValue("build_property.Existing", out var existing));
        Assert.Equal("keep", existing);
        Assert.True(provider.GlobalOptions.TryGetValue("build_property.CustomFlag", out var flag));
        Assert.Equal("enabled", flag);
    }

    [Fact]
    public async Task ComposesNestedTestCodeWithoutLosingDiagnostics()
    {
        var expected = new DiagnosticExpectation(ProbeAnalyzer.Rule.Id, DiagnosticSeverity.Warning);
        var inner = TestCode.Create($$"""
            class {{InterpolateDiagnostic("BadName", expected)}}
            {
            }
            """);
        var source = TestCode.Create($$"""
            namespace A
            {
            {{inner.Indent(4)}}
            }
            namespace B
            {
            {{inner.Indent(4)}}
            }
            """);

        await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithSource(source)
            .RunAsync();
    }

    [Fact]
    public async Task EnsuresIsGlobalWhenMergingBuildPropertiesIntoGlobalConfig()
    {
        var outcome = await AnalyzerTestBuilder
            .For<ProbeAnalyzer, DefaultVerifier>()
            .WithGlobalConfig("build_property.Existing = keep\n[/0/Test0.cs]\nfile_only = kept\n")
            .WithGlobalConfig("is_global = true\nbuild_property.FromSecond = second\n")
            .WithBuildProperty("Added", "yes")
            .WithSource("class GoodName { }")
            .RunAsync();

        var provider = outcome.Document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider;
        var globalOptions = provider.GlobalOptions;
        Assert.True(globalOptions.TryGetValue("build_property.Existing", out var existing));
        Assert.Equal("keep", existing);
        Assert.True(globalOptions.TryGetValue("build_property.FromSecond", out var fromSecond));
        Assert.Equal("second", fromSecond);
        Assert.True(globalOptions.TryGetValue("build_property.Added", out var added));
        Assert.Equal("yes", added);
        var treeOptions = provider.GetOptions((await outcome.Document.GetSyntaxTreeAsync())!);
        Assert.True(treeOptions.TryGetValue("file_only", out var fileOnly));
        Assert.Equal("kept", fileOnly);
    }
}
