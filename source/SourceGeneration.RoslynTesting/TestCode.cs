using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Testing;

namespace SourceGeneration.Testing;

/// <summary>
/// Source code and the diagnostics declared by its interpolated markers.
/// </summary>
public sealed class TestCode
{
    private static readonly Regex MarkerPrefix = new(@"\{\|#(\d+):", RegexOptions.CultureInvariant);

    private readonly LocatedExpectation[] markedDiagnostics;

    private TestCode(string source, LocatedExpectation[] markedDiagnostics)
    {
        Source = source;
        this.markedDiagnostics = markedDiagnostics;
    }

    public string Source { get; }

    internal IReadOnlyList<DiagnosticResult> ExpectedDiagnostics
    {
        get
        {
            if (markedDiagnostics.Length == 0)
            {
                return Array.Empty<DiagnosticResult>();
            }

            var results = new DiagnosticResult[markedDiagnostics.Length];
            for (var i = 0; i < markedDiagnostics.Length; i++)
            {
                var marked = markedDiagnostics[i];
                results[i] = new DiagnosticResult(
                    marked.Expectation.Id,
                    marked.Expectation.Severity).WithLocation(marked.Location);
            }

            return results;
        }
    }

    public static TestCode Create(string source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return new TestCode(source, []);
    }

    public static TestCode Create(TestCodeHandler handler)
    {
        return handler.Build();
    }

    /// <summary>Indents every non-empty line by <paramref name="spaces"/> spaces.</summary>
    public TestCode Indent(int spaces)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(spaces);
        if (spaces == 0 || Source.Length == 0)
        {
            return this;
        }

        var prefix = new string(' ', spaces);
        var lines = Source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length > 0 && lines[i] != "\r")
            {
                lines[i] = prefix + lines[i];
            }
        }

        return new TestCode(string.Join("\n", lines), markedDiagnostics);
    }

    /// <inheritdoc cref="string.ReplaceLineEndings(string)"/>
    public TestCode ReplaceLineEndings(string replacement)
    {
        return new TestCode(Source.ReplaceLineEndings(replacement), markedDiagnostics);
    }

    /// <summary>Separates the source from its markup.</summary>
    public ParsedTestCode Parse()
    {
        var expectations = new Dictionary<int, DiagnosticExpectation>(markedDiagnostics.Length);
        foreach (var marked in markedDiagnostics)
        {
            expectations.Add(marked.Location, marked.Expectation);
        }

        return new ParsedTestCode(Source, expectations);
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return Source;
    }

    private readonly record struct LocatedExpectation(int Location, DiagnosticExpectation Expectation);

    [InterpolatedStringHandler]
    public ref struct TestCodeHandler
    {
        private DefaultInterpolatedStringHandler builder;
        private readonly List<LocatedExpectation> markedDiagnostics;

        public TestCodeHandler(int literalLength, int formattedCount)
        {
            builder = new DefaultInterpolatedStringHandler(literalLength, formattedCount);
            markedDiagnostics = new List<LocatedExpectation>(formattedCount);
        }

        public void AppendLiteral(string value)
        {
            builder.AppendLiteral(value);
        }

        public void AppendFormatted(TestCode code)
        {
            ArgumentNullException.ThrowIfNull(code);

            if (code.markedDiagnostics.Length == 0)
            {
                builder.AppendLiteral(code.Source);
                return;
            }

            var remapped = new Dictionary<int, int>(code.markedDiagnostics.Length);
            foreach (var marked in code.markedDiagnostics)
            {
                if (!remapped.TryGetValue(marked.Location, out var fresh))
                {
                    fresh = MarkupMarkers.Next();
                    remapped.Add(marked.Location, fresh);
                }

                markedDiagnostics.Add(new LocatedExpectation(fresh, marked.Expectation));
            }

            var rewritten = MarkerPrefix.Replace(code.Source, match =>
            {
                var id = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                return remapped.TryGetValue(id, out var fresh)
                    ? string.Concat("{|#", fresh.ToString(CultureInfo.InvariantCulture), ":")
                    : match.Value;
            });
            builder.AppendLiteral(rewritten);
        }

        public void AppendFormatted(TestCode code, int alignment)
        {
            throw new FormatException("TestCode values do not support alignment.");
        }

        public void AppendFormatted(TestCode code, string? format)
        {
            throw new FormatException("TestCode values do not support format strings.");
        }

        public void AppendFormatted(TestCode code, int alignment, string? format)
        {
            throw new FormatException("TestCode values do not support alignment or format strings.");
        }

        public void AppendFormatted(DiagnosticInterpolation marker)
        {
            if (marker.Expectation is null)
            {
                builder.AppendFormatted(marker);
                return;
            }

            var location = MarkupMarkers.Next();
            builder.AppendLiteral("{|#");
            builder.AppendFormatted(location);
            builder.AppendLiteral(":");
            builder.AppendLiteral(marker.Source);
            builder.AppendLiteral("|}");

            markedDiagnostics.Add(new LocatedExpectation(location, marker.Expectation));
        }

        public void AppendFormatted(DiagnosticInterpolation marker, int alignment)
        {
            throw new FormatException("Diagnostic markers do not support alignment.");
        }

        public void AppendFormatted(DiagnosticInterpolation marker, string? format)
        {
            throw new FormatException("Diagnostic markers do not support format strings.");
        }

        public void AppendFormatted(
            DiagnosticInterpolation marker,
            int alignment,
            string? format)
        {
            throw new FormatException("Diagnostic markers do not support alignment or format strings.");
        }

        public void AppendFormatted<T>(T value)
        {
            builder.AppendFormatted(value);
        }

        public void AppendFormatted<T>(T value, string? format)
        {
            builder.AppendFormatted(value, format);
        }

        public void AppendFormatted<T>(T value, int alignment)
        {
            builder.AppendFormatted(value, alignment);
        }

        public void AppendFormatted<T>(T value, int alignment, string? format)
        {
            builder.AppendFormatted(value, alignment, format);
        }

        public void AppendFormatted(ReadOnlySpan<char> value)
        {
            builder.AppendFormatted(value);
        }

        internal TestCode Build()
        {
            var source = builder.ToStringAndClear();
            return new TestCode(source, markedDiagnostics.ToArray());
        }
    }
}
