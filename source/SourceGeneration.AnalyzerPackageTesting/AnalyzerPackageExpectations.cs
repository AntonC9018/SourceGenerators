using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace SourceGeneration.Testing;

/// <summary>
/// Declares what a build of the consumer reports. Declared diagnostics must match the reported
/// warnings and errors exactly, including those of the compiler.
/// </summary>
public abstract class AnalyzerPackageExpectations<TSelf>
    where TSelf : AnalyzerPackageExpectations<TSelf>
{
    private protected AnalyzerPackageExpectations()
    {
    }

    /// <summary>Expects a diagnostic at a named span, and checks its severity if specified.</summary>
    public TSelf ExpectDiagnostic(
        DiagnosticDescriptor rule,
        TestSpan span,
        DiagnosticSeverity? severity = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectDiagnostic(rule.Id, span, severity);
    }

    /// <inheritdoc cref="ExpectDiagnostic(DiagnosticDescriptor, TestSpan, DiagnosticSeverity?)"/>
    public TSelf ExpectDiagnostic(string id, TestSpan span, DiagnosticSeverity? severity = null)
    {
        ArgumentNullException.ThrowIfNull(span);

        return Expect(point => point.WithDiagnostics([new ExpectedDiagnostic(id, severity, span)]));
    }

    /// <summary>Expects a diagnostic at any location, and checks its severity if specified.</summary>
    public TSelf ExpectDiagnostic(DiagnosticDescriptor rule, DiagnosticSeverity? severity = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectDiagnostic(rule.Id, severity);
    }

    /// <inheritdoc cref="ExpectDiagnostic(DiagnosticDescriptor, DiagnosticSeverity?)"/>
    public TSelf ExpectDiagnostic(string id, DiagnosticSeverity? severity = null)
    {
        return Expect(point => point.WithDiagnostics(
            [new ExpectedDiagnostic(id, severity, span: null)]));
    }

    /// <summary>Expects this many diagnostics of the rule, at any location.</summary>
    public TSelf ExpectDiagnosticCount(DiagnosticDescriptor rule, int count)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectDiagnosticCount(rule.Id, count);
    }

    /// <inheritdoc cref="ExpectDiagnosticCount(DiagnosticDescriptor, int)"/>
    public TSelf ExpectDiagnosticCount(string id, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        var expected = new ExpectedDiagnostic(id, severity: null, span: null);
        return Expect(point => point.WithDiagnostics(Enumerable.Repeat(expected, count)));
    }

    public TSelf ExpectNoDiagnostics()
    {
        return Expect(point => point with { Diagnostics = [] });
    }

    /// <summary>
    /// Runs the consumer, and expects it to print the value. Line endings and white space at the end
    /// are ignored.
    /// </summary>
    public TSelf ExpectOutput(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Expect(point => point with { Output = value });
    }

    /// <summary>
    /// Runs <c>dotnet format analyzers</c> for these rules, again and again until it changes nothing.
    /// </summary>
    public AnalyzerPackageFixBuilder Fix(params DiagnosticDescriptor[] rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return Fix(rules.Select(rule => rule.Id).ToArray());
    }

    /// <inheritdoc cref="Fix(DiagnosticDescriptor[])"/>
    public AnalyzerPackageFixBuilder Fix(params string[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Length == 0)
        {
            throw new ArgumentException("Select at least one rule to fix.", nameof(ids));
        }

        var test = Build();
        return new AnalyzerPackageFixBuilder(
            test,
            new PackageTestPoint { Fix = new PackageFix([.. ids], FormatsWhitespace: false) });
    }

    /// <exception cref="AnalyzerPackageTestException">An expectation is not met.</exception>
    public Task RunAsync()
    {
        return Build().RunAsync();
    }

    private protected abstract TSelf Expect(Func<PackageTestPoint, PackageTestPoint> change);

    private protected abstract AnalyzerPackageTest Build();
}
