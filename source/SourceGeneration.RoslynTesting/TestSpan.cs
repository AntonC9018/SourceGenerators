using System;
using System.Threading;

namespace SourceGeneration.Testing;

/// <summary>
/// Names a piece of test source, so fixes and expectations can refer to it.
/// Interpolate the span into <see cref="TestCode"/> or into another span exactly once.
/// </summary>
public sealed class TestSpan
{
    private TestSpan(string text)
    {
        Text = text;
        Marker = MarkupMarkers.Next();
    }

    /// <summary>The spanned source, including the markup of nested spans.</summary>
    public string Text { get; }

    /// <summary>The number of the Roslyn testing markup location.</summary>
    internal int Marker { get; }

    public static TestSpan Create(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);

        return new TestSpan(text);
    }

    /// <summary>Returns the spanned source wrapped in Roslyn testing markup.</summary>
    public override string ToString()
    {
        return $"{{|#{Marker}:{Text}|}}";
    }
}

/// <summary>
/// Numbers markup locations. Roslyn testing requires them to be unique across all files of a test.
/// </summary>
internal static class MarkupMarkers
{
    private static int last = -1;

    public static int Next()
    {
        return Interlocked.Increment(ref last);
    }
}
