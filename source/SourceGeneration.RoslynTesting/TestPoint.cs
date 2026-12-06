using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Testing;

namespace SourceGeneration.Testing;

/// <summary>
/// A state of the source in a test: the original, or the result of a fix. Only what is declared
/// here gets checked.
/// </summary>
internal sealed record TestPoint
{
    /// <summary>The fix which leads here, or <see langword="null"/> for the original source.</summary>
    public FixStep? Fix { get; init; }

    /// <summary>All diagnostics at this point, or <see langword="null"/> to not check them.</summary>
    public ImmutableArray<ExpectedDiagnostic>? Diagnostics { get; init; }

    public ImmutableArray<OfferedFixes> OfferedFixes { get; init; } = [];

    public ImmutableArray<UnavailableFix> UnavailableFixes { get; init; } = [];

    public bool Compiles { get; init; }

    /// <summary>The output of the program, or <see langword="null"/> to not check it.</summary>
    public string? Output { get; init; }

    public bool HasSameOutput { get; init; }

    public bool HasExpectations =>
        Diagnostics is not null
        || !OfferedFixes.IsEmpty
        || !UnavailableFixes.IsEmpty
        || Compiles
        || Output is not null
        || HasSameOutput;

    /// <summary>Expects diagnostics, or none if there are none so far.</summary>
    public TestPoint WithDiagnostics(IEnumerable<ExpectedDiagnostic> expected)
    {
        return this with { Diagnostics = (Diagnostics ?? []).AddRange(expected) };
    }

    public TestPoint WithOfferedFixes(string diagnosticId, TestSpan? span, string[] keys)
    {
        var fixes = new OfferedFixes(diagnosticId, span, [.. keys]);
        return this with { OfferedFixes = OfferedFixes.Add(fixes) };
    }

    public TestPoint WithUnavailableFix(string diagnosticId, TestSpan? span, string? key)
    {
        var fix = new UnavailableFix(diagnosticId, span, key);
        return this with { UnavailableFixes = UnavailableFixes.Add(fix) };
    }
}

/// <summary>An expected diagnostic, by how it is located.</summary>
internal abstract record ExpectedDiagnostic(DiagnosticResult Result)
{
    /// <summary>A diagnostic located by a named span.</summary>
    internal sealed record AtSpan(DiagnosticResult Result, TestSpan Span) : ExpectedDiagnostic(Result);

    /// <summary>A diagnostic at any location.</summary>
    internal sealed record Anywhere(DiagnosticResult Result) : ExpectedDiagnostic(Result);

    /// <summary>A diagnostic whose location, if any, is part of the result.</summary>
    internal sealed record Exact(DiagnosticResult Result) : ExpectedDiagnostic(Result);
}

/// <summary>The fixes a finding offers, in order.</summary>
internal sealed record OfferedFixes(string DiagnosticId, TestSpan? Span, ImmutableArray<string> Keys);

/// <summary>A fix that must not be offered. Without a key, no fix may be offered at all.</summary>
internal sealed record UnavailableFix(string DiagnosticId, TestSpan? Span, string? Key);

/// <summary>The option to apply, and the findings to apply it to.</summary>
internal sealed record FixStep(string DiagnosticId, string? Key, FixTarget Target);

internal abstract record FixTarget
{
    /// <summary>The findings at these spans, one after another.</summary>
    internal sealed record Spans(ImmutableArray<TestSpan> Values) : FixTarget;

    /// <summary>The only finding.</summary>
    internal sealed record Single : FixTarget;

    /// <summary>The first finding, repeatedly, until there are none.</summary>
    internal sealed record Each : FixTarget;

    /// <summary>All findings in a scope, through Fix All.</summary>
    internal sealed record All(FixAllScope Scope) : FixTarget;
}
