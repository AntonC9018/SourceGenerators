using System;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using ProbeRules;
using Xunit;
using static SourceGeneration.Testing.DiagnosticMarkers;

namespace SourceGeneration.Testing.Tests;

public sealed class AnalyzerPackageTestBuilderTests
{
    // The compiler reports this when a program uses a name that does not exist.
    private const string UnknownNameError = "CS0103";

    private static readonly TestSpan BadName = TestSpan.Create("NameBad");

    [Fact]
    public async Task ChecksPositionsAndSeverities()
    {
        var other = TestSpan.Create("OtherBad");

        await Create()
            .WithSource($"class {BadName};")
            .WithSource("Nested/Other.cs", $"\n  class {other};")
            .WithSource("Generated.g.cs", "class GeneratedBad;")
            .WithOnlyRules(ProbeAnalyzer.FixableRule)
            .ExpectDiagnostic(ProbeAnalyzer.FixableRule, BadName, DiagnosticSeverity.Warning)
            .ExpectDiagnostic(ProbeAnalyzer.FixableRule, other)
            .ExpectConfigurableSeverity()
            .RunAsync();
    }

    [Fact]
    public async Task FailsForOtherDiagnostics()
    {
        var wrongPlace = TestSpan.Create("class");

        var exception = await Assert.ThrowsAsync<AnalyzerPackageTestException>(
            () => Create()
                .WithSource($"{wrongPlace} NameBad;")
                .ExpectDiagnostic(ProbeAnalyzer.FixableRule, wrongPlace)
                .RunAsync());

        Assert.Contains("Missing diagnostics:", exception.Message);
        Assert.Contains("Unexpected diagnostics:", exception.Message);
    }

    [Fact]
    public Task TurnsOffRulesThatPackageConfigures() =>
        Create()
            .WithSource("class NameConfigured; class NameBad;")
            .WithOnlyRules(ProbeAnalyzer.FixableRule)
            .ExpectDiagnostic(ProbeAnalyzer.FixableRule)
            .RunAsync();

    [Fact]
    public Task KeepsRulesOfPackageByDefault() =>
        Create()
            .WithSource(TestCode.Create(
                $"class {InterpolateDiagnostic("NameConfigured", ProbeAnalyzer.ConfiguredRule)};"))
            .RunAsync();

    [Fact]
    public Task ReadsConfigurationOfTest() =>
        Create()
            .WithSource("class NameManual; class NameBad;")
            .WithBuildProperty("ProbeSuffix", "Manual")
            .WithEditorConfigFromPackage("config/Probe.editorconfig")
            .WithSeverity(ProbeAnalyzer.ManualRule, ReportDiagnostic.Error)
            .ExpectDiagnostic(ProbeAnalyzer.ManualRule, DiagnosticSeverity.Error)
            .ExpectDiagnostic(ProbeAnalyzer.FixableRule, DiagnosticSeverity.Error)
            .ExpectNoFix(ProbeAnalyzer.ManualRule)
            .RunAsync();

    [Fact]
    public Task TurnsOffRulesThatCopiedEditorConfigSets() =>
        Create()
            .WithSource("class NameManual; class NameBad;")
            .WithBuildProperty("ProbeSuffix", "Manual")
            .WithEditorConfigFromPackage("config/Probe.editorconfig")
            .WithOnlyRules(ProbeAnalyzer.ManualRule)
            .ExpectDiagnostic(ProbeAnalyzer.ManualRule)
            .RunAsync();

    [Fact]
    public Task ReferencesAdditionalProject() =>
        Create()
            .WithSource("System.Console.WriteLine(Library.Name);")
            .WithAdditionalProject(
                "Library",
                "public static class Library { public static string Name => \"library\"; } class NameBad;")
            .ExpectOutput("library")
            .RunAsync();

    [Fact]
    public Task AppliesFixAndComparesOutput()
    {
        var manual = TestSpan.Create("NameManual");

        return Create()
            .WithBuildProperty("ProbeSuffix", "Manual")
            .WithSource("System.Console.WriteLine(1 + 1); class NameBad; class OtherBad;  class NameManual;")
            .ExpectDiagnosticCount(ProbeAnalyzer.FixableRule, 2)
            .ExpectDiagnostic(ProbeAnalyzer.ManualRule)
            .Fix(ProbeAnalyzer.FixableRule)
            .WithWhitespaceFormatting()
            .ExpectSource($"System.Console.WriteLine(1 + 1); class Name; class Other; class {manual};")
            .ExpectDiagnostic(ProbeAnalyzer.ManualRule, manual)
            .ExpectOutput("2")
            .ExpectSameOutput()
            .RunAsync();
    }

    [Fact]
    public Task RunsOnlyFixedProgramWhenOriginalDoesNotCompile() =>
        Create()
            .WithSource("System.Console.WriteLine(2); class NameBad;")
            .WithSeverity(ProbeAnalyzer.FixableRule, ReportDiagnostic.Error)
            .ExpectDiagnostic(ProbeAnalyzer.FixableRule, DiagnosticSeverity.Error)
            .Fix(ProbeAnalyzer.FixableRule)
            .ExpectSource("System.Console.WriteLine(2); class Name;")
            .ExpectOutput("2")
            .RunAsync();

    [Fact]
    public Task FixesRulesBelowWarning() =>
        Create()
            .WithSource("./Nested/Other.cs", "class NameBad;")
            .WithSeverity(ProbeAnalyzer.FixableRule, ReportDiagnostic.Info)
            .ExpectNoDiagnostics()
            .Fix(ProbeAnalyzer.FixableRule)
            .ExpectSource("Nested/Other.cs", "class Name;")
            .RunAsync();

    [Theory]
    [InlineData("../Other.cs")]
    [InlineData("\\Other.cs")]
    [InlineData(".")]
    public void RejectsPathOutsideProject(string path)
    {
        Assert.Throws<ArgumentException>(() => Create().WithSource(path, "class C;"));
    }

    [Fact]
    public async Task FailsWhenFixedSourceDiffers()
    {
        var exception = await Assert.ThrowsAsync<AnalyzerPackageTestException>(
            () => CreateFix().ExpectSource("class Other;").RunAsync());

        Assert.Contains("Actual:\nclass Name;", exception.Message);
    }

    [Fact]
    public async Task FailsWhenChangedFileIsUndeclared()
    {
        var exception = await Assert.ThrowsAsync<AnalyzerPackageTestException>(
            () => CreateFix().ExpectNoDiagnostics().RunAsync());

        Assert.Contains("not declared with ExpectSource", exception.Message);
    }

    [Fact]
    public async Task FailsWhenFixChangesNothing()
    {
        var exception = await Assert.ThrowsAsync<AnalyzerPackageTestException>(
            () => Create()
                .WithSource("class Name;")
                .Fix(ProbeAnalyzer.FixableRule)
                .RunAsync());

        Assert.Contains("No fix was applied", exception.Message);
    }

    [Fact]
    public async Task FailsWhenUnexpectedFixExists()
    {
        var exception = await Assert.ThrowsAsync<AnalyzerPackageTestException>(
            () => Create()
                .WithSource($"class {BadName};")
                .ExpectDiagnostic(ProbeAnalyzer.FixableRule, BadName)
                .ExpectNoFix(ProbeAnalyzer.FixableRule)
                .RunAsync());

        Assert.Contains("Expected no fix", exception.Message);
    }

    [Fact]
    public Task ChecksCompilerErrors()
    {
        var name = TestSpan.Create("Missing");

        return Create()
            .WithSource($"class C {{ int M() => {name}; }}")
            .ExpectDiagnostic(UnknownNameError, name, DiagnosticSeverity.Error)
            .RunAsync();
    }

    [Fact]
    public async Task RejectsSpanOutsideSources()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Create()
                .WithSource("class C;")
                .ExpectDiagnostic(ProbeAnalyzer.FixableRule, BadName)
                .RunAsync());
    }

    private static AnalyzerPackageTestBuilder Create()
    {
        return AnalyzerPackageTestBuilder.For("tests/ProbeRules/ProbeRules.csproj");
    }

    private static AnalyzerPackageFixBuilder CreateFix()
    {
        return Create()
            .WithSource("class NameBad;")
            .ExpectDiagnostic(ProbeAnalyzer.FixableRule)
            .Fix(ProbeAnalyzer.FixableRule);
    }
}
