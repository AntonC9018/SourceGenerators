using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Testing;

namespace SourceGeneration.Testing;

/// <summary>
/// Declares what is expected of test source. Declared diagnostics must match the reported ones
/// exactly.
/// </summary>
public abstract class TestExpectations<TSelf>
    where TSelf : TestExpectations<TSelf>
{
    private const DiagnosticOptions SpanOnly =
        DiagnosticOptions.IgnoreAdditionalLocations | DiagnosticOptions.IgnoreSeverity;

    private protected TestExpectations()
    {
    }

    /// <summary>Expects a Roslyn testing diagnostic.</summary>
    public TSelf ExpectDiagnostic(DiagnosticResult expected)
    {
        return Expect(new ExpectedDiagnostic.Exact(expected));
    }

    /// <summary>Expects Roslyn testing diagnostics.</summary>
    public TSelf ExpectDiagnostics(IEnumerable<DiagnosticResult> expected)
    {
        ArgumentNullException.ThrowIfNull(expected);

        var results = expected.Select(result => new ExpectedDiagnostic.Exact(result)).ToArray();
        return Expect(point => point.WithDiagnostics(results));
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

        return Expect(new ExpectedDiagnostic.AtSpan(CreateResult(id, severity), span));
    }

    /// <summary>
    /// Expects a diagnostic at any location, and checks its severity if specified. Use this for
    /// source which can't name a span, such as code created by a fix.
    /// </summary>
    public TSelf ExpectDiagnostic(DiagnosticDescriptor rule, DiagnosticSeverity? severity = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectDiagnostic(rule.Id, severity);
    }

    /// <inheritdoc cref="ExpectDiagnostic(DiagnosticDescriptor, DiagnosticSeverity?)"/>
    public TSelf ExpectDiagnostic(string id, DiagnosticSeverity? severity = null)
    {
        return Expect(new ExpectedDiagnostic.Anywhere(CreateResult(id, severity)));
    }

    /// <summary>Expects this many diagnostics of the rule, at any location.</summary>
    public TSelf ExpectDiagnosticCount(DiagnosticDescriptor rule, int count)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        return Expect(point => point.WithDiagnostics(Enumerable.Repeat(
            new ExpectedDiagnostic.Anywhere(CreateResult(rule.Id, severity: null)), count)));
    }

    public TSelf ExpectNoDiagnostics()
    {
        return Expect(point => point with { Diagnostics = [] });
    }

    /// <summary>Expects no compiler errors and no nullability warnings.</summary>
    public TSelf ExpectCompiles()
    {
        return Expect(point => point with { Compiles = true });
    }

    /// <summary>Expects <c>public static string C.Run()</c> to return the value.</summary>
    public TSelf ExpectOutput(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Expect(point => point with { Output = value });
    }

    private protected abstract TSelf Expect(Func<TestPoint, TestPoint> change);

    private TSelf Expect(ExpectedDiagnostic expected)
    {
        return Expect(point => point.WithDiagnostics([expected]));
    }

    private static DiagnosticResult CreateResult(string id, DiagnosticSeverity? severity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return severity is { } value
            ? new DiagnosticResult(id, value).WithOptions(DiagnosticOptions.IgnoreAdditionalLocations)
            : new DiagnosticResult(id, DiagnosticSeverity.Warning).WithOptions(SpanOnly);
    }
}
