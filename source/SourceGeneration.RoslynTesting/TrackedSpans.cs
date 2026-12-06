using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.Text;

namespace SourceGeneration.Testing;

/// <summary>Follows named spans through the edits of fixes.</summary>
internal sealed class TrackedSpans
{
    private readonly Dictionary<string, TrackedSpan?> spans = [];

    /// <summary>Reads the spans of a file from its markup.</summary>
    public void Add(string projectName, string path, string markup)
    {
        TestFileMarkupParser.GetSpans(markup, out _, out ImmutableDictionary<string, ImmutableArray<TextSpan>> marked);
        foreach (var (marker, locations) in marked)
        {
            spans[marker] = new TrackedSpan(projectName, path, locations[0]);
        }
    }

    /// <summary>Finds a span, or explains why there is none.</summary>
    public (TrackedSpan? Span, string? Problem) Find(TestSpan span)
    {
        var marker = "#" + span.Marker.ToString(CultureInfo.InvariantCulture);
        if (!spans.TryGetValue(marker, out var tracked))
        {
            return (null, $"The span '{span.Text}' is not in the test source.");
        }

        return tracked is null
            ? (null, $"An earlier fix replaced the span '{span.Text}'.")
            : (tracked, null);
    }

    public void Move(string projectName, string path, IReadOnlyCollection<TextChange> changes)
    {
        foreach (var (marker, tracked) in spans.ToArray())
        {
            if (tracked?.ProjectName == projectName && tracked.Path == path)
            {
                spans[marker] = Move(tracked.Span, changes) is { } moved
                    ? tracked with { Span = moved }
                    : null;
            }
        }
    }

    public void Rename(string projectName, string oldPath, string newPath)
    {
        if (oldPath == newPath)
        {
            return;
        }

        foreach (var (marker, tracked) in spans.ToArray())
        {
            if (tracked?.ProjectName == projectName && tracked.Path == oldPath)
            {
                spans[marker] = tracked with { Path = newPath };
            }
        }
    }

    public void Remove(string projectName, string path)
    {
        foreach (var (marker, tracked) in spans.ToArray())
        {
            if (tracked?.ProjectName == projectName && tracked.Path == path)
            {
                spans[marker] = null;
            }
        }
    }

    /// <summary>
    /// An edit before the span shifts it, one strictly inside resizes it, and one which replaces it
    /// or crosses its edge loses it.
    /// </summary>
    private static TextSpan? Move(TextSpan span, IReadOnlyCollection<TextChange> changes)
    {
        var start = span.Start;
        var end = span.End;
        foreach (var change in changes)
        {
            var growth = (change.NewText?.Length ?? 0) - change.Span.Length;
            if (change.Span.End <= span.Start)
            {
                start += growth;
                end += growth;
            }
            else if (change.Span.Start >= span.End)
            {
                continue;
            }
            else if (span.Contains(change.Span) && change.Span != span)
            {
                end += growth;
            }
            else
            {
                return null;
            }
        }

        return TextSpan.FromBounds(start, end);
    }
}

internal sealed record TrackedSpan(string ProjectName, string Path, TextSpan Span)
{
    public bool IsAt(Document document, Location location)
    {
        return document.Project.Name == ProjectName
            && location.SourceTree?.FilePath == Path
            && location.SourceSpan == Span;
    }
}
