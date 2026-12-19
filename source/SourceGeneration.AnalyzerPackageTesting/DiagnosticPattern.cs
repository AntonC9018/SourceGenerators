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
        // The index of the pattern that each diagnostic belongs to.
        var owners = new int?[reported.Length];
        var missing = new List<DiagnosticPattern>();
        for (var index = 0; index < expected.Length; index++)
        {
            if (!TryAssign(index, new HashSet<int>()))
            {
                missing.Add(expected[index]);
            }
        }

        var unexpected = reported.Where((_, index) => owners[index] is null).ToList();
        if (missing.Count == 0 && unexpected.Count == 0)
        {
            return null;
        }

        var difference = new StringBuilder();
        AppendList(difference, "Missing diagnostics:", missing);
        AppendList(difference, "Unexpected diagnostics:", unexpected);
        return difference.ToString();

        // A diagnostic can match several patterns, so an earlier pattern moves to another diagnostic
        // when a later one needs its first choice.
        bool TryAssign(int pattern, HashSet<int> visited)
        {
            for (var index = 0; index < reported.Length; index++)
            {
                if (!expected[pattern].Matches(reported[index]) || !visited.Add(index))
                {
                    continue;
                }

                if (owners[index] is not { } owner || TryAssign(owner, visited))
                {
                    owners[index] = pattern;
                    return true;
                }
            }

            return false;
        }
    }

    public override string ToString()
    {
        return $"{Location?.ToString() ?? "(any location)"}: {Severity?.ToString() ?? "(any severity)"} {Id}";
    }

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
