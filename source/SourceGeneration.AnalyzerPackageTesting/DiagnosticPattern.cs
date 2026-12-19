using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace SourceGeneration.Testing;

/// <summary>A place in a file. The path is relative to the consumer project.</summary>
internal sealed record FileSpan(string Path, LinePositionSpan Span)
{
    public override string ToString()
    {
        return $"{Path}{Span}";
    }
}

internal sealed record ReportedDiagnostic(
    string Id,
    DiagnosticSeverity Severity,
    FileSpan? Location,
    string Message)
{
    public override string ToString()
    {
        return $"{Location?.ToString() ?? "(no location)"}: {Severity} {Id}: {Message}";
    }
}

/// <summary>Matches reported diagnostics. A part which is <see langword="null"/> matches any.</summary>
internal sealed record DiagnosticPattern(
    string Id,
    DiagnosticSeverity? Severity,
    FileSpan? Location)
{
    /// <summary>Describes the difference, or returns <see langword="null"/> if there is none.</summary>
    public static string? FindDifference(
        ImmutableArray<DiagnosticPattern> expected,
        ImmutableArray<ReportedDiagnostic> reported)
    {
        var unexpected = reported.ToList();
        var missing = new List<DiagnosticPattern>();

        // The most specific patterns choose first, so the others can't take their diagnostic.
        foreach (var pattern in expected.OrderByDescending(pattern => pattern.Specificity))
        {
            var index = unexpected.FindIndex(pattern.Matches);
            if (index < 0)
            {
                missing.Add(pattern);
                continue;
            }

            unexpected.RemoveAt(index);
        }

        if (missing.Count == 0 && unexpected.Count == 0)
        {
            return null;
        }

        var difference = new StringBuilder();
        AppendList(difference, "Missing diagnostics:", missing);
        AppendList(difference, "Unexpected diagnostics:", unexpected);
        return difference.ToString();
    }

    public override string ToString()
    {
        return $"{Location?.ToString() ?? "(any location)"}: {Severity?.ToString() ?? "(any severity)"} {Id}";
    }

    private int Specificity => (Location is null ? 0 : 2) + (Severity is null ? 0 : 1);

    private bool Matches(ReportedDiagnostic diagnostic)
    {
        if (diagnostic.Id != Id)
        {
            return false;
        }

        if (Severity is not null && diagnostic.Severity != Severity)
        {
            return false;
        }

        return Location is null || diagnostic.Location == Location;
    }

    private static void AppendList<T>(StringBuilder text, string title, List<T> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        text.AppendLine(title);
        foreach (var item in items)
        {
            text.Append("  ").Append(item).AppendLine();
        }
    }
}
