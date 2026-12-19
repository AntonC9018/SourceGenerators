using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace SourceGeneration.Testing.Tests;

public sealed class DiagnosticPatternTests
{
    private const string Id = "PROBE001";

    private static readonly FileSpan Location = new("Source.cs", new LinePositionSpan(new(0, 0), new(0, 1)));
    private static readonly DiagnosticPattern AtLocation = new(Id, Severity: null, Location);
    private static readonly DiagnosticPattern AnyError = new(Id, DiagnosticSeverity.Error, Location: null);
    private static readonly ReportedDiagnostic Error = new(Id, DiagnosticSeverity.Error, Location, "");
    private static readonly ReportedDiagnostic Warning = new(Id, DiagnosticSeverity.Warning, Location, "");

    [Fact]
    public void MatchesOverlappingPatternsInAnyOrder()
    {
        Assert.Null(DiagnosticPattern.FindDifference([AtLocation, AnyError], [Error, Warning]));
        Assert.Null(DiagnosticPattern.FindDifference([AtLocation, AnyError], [Warning, Error]));
        Assert.Null(DiagnosticPattern.FindDifference([AnyError, AtLocation], [Error, Warning]));
    }

    [Fact]
    public void UsesEachDiagnosticOnce()
    {
        Assert.Contains(
            "Missing diagnostics:",
            DiagnosticPattern.FindDifference([AtLocation, AnyError], [Error]));
        Assert.Contains(
            "Unexpected diagnostics:",
            DiagnosticPattern.FindDifference([AtLocation], [Error, Warning]));
    }
}
