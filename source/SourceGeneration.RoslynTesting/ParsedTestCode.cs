using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.Text;

namespace SourceGeneration.Testing;

/// <summary>Test source without its markup, and the places that the markup named.</summary>
public sealed class ParsedTestCode
{
    private const char LocationPrefix = '#';

    private readonly Dictionary<string, LinePositionSpan> locations = [];

    internal ParsedTestCode(
        string markup,
        IReadOnlyDictionary<int, DiagnosticExpectation> expectations)
    {
        TestFileMarkupParser.GetSpans(
            markup,
            out var text,
            out ImmutableDictionary<string, ImmutableArray<TextSpan>> markedSpans);
        Text = text;

        var lines = SourceText.From(text).Lines;
        var diagnostics = new List<MarkedDiagnostic>();
        foreach (var (name, spans) in markedSpans)
        {
            foreach (var span in spans)
            {
                var position = lines.GetLinePositionSpan(span);
                if (name.Length == 0)
                {
                    throw new FormatException(
                        $"The markup at {position} names no diagnostic. Use InterpolateDiagnostic or TestSpan.");
                }

                if (name[0] != LocationPrefix)
                {
                    diagnostics.Add(new MarkedDiagnostic(name, Severity: null, position));
                    continue;
                }

                if (!locations.TryAdd(name, position))
                {
                    throw new FormatException($"The span '{text.Substring(span.Start, span.Length)}' is used twice.");
                }
            }
        }

        foreach (var (location, expectation) in expectations)
        {
            diagnostics.Add(new MarkedDiagnostic(
                expectation.Id,
                expectation.Severity,
                locations[FormatLocation(location)]));
        }

        Diagnostics = [.. diagnostics.OrderBy(diagnostic => diagnostic.Span.Start)];
    }

    public string Text { get; }

    /// <summary>The diagnostics declared with <c>InterpolateDiagnostic</c>.</summary>
    public ImmutableArray<MarkedDiagnostic> Diagnostics { get; }

    /// <summary>Finds a span, or returns <see langword="null"/> if it isn't in this source.</summary>
    public LinePositionSpan? Find(TestSpan span)
    {
        ArgumentNullException.ThrowIfNull(span);

        return locations.TryGetValue(FormatLocation(span.Marker), out var position)
            ? position
            : null;
    }

    private static string FormatLocation(int marker)
    {
        return FormattableString.Invariant($"{LocationPrefix}{marker}");
    }
}

/// <summary>A diagnostic declared inside test source. Without a severity, any is expected.</summary>
public sealed record MarkedDiagnostic(string Id, DiagnosticSeverity? Severity, LinePositionSpan Span);
