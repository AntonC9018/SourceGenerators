using System;

namespace SourceGeneration.Testing;

/// <summary>
/// Expects the result of a fix. Every file that the fix changes must be declared with
/// <c>ExpectSource</c>. Diagnostics are only checked if some are declared, but the build must not fail
/// because of others.
/// </summary>
public sealed class AnalyzerPackageFixBuilder : AnalyzerPackageExpectations<AnalyzerPackageFixBuilder>
{
    private readonly AnalyzerPackageTest previous;
    private PackageTestPoint point;

    internal AnalyzerPackageFixBuilder(AnalyzerPackageTest previous, PackageTestPoint point)
    {
        this.previous = previous;
        this.point = point;
    }

    /// <summary>Also runs <c>dotnet format whitespace</c>, after every pass.</summary>
    public AnalyzerPackageFixBuilder WithWhitespaceFormatting()
    {
        return Expect(current => current with { Fix = current.Fix! with { FormatsWhitespace = true } });
    }

    /// <summary>
    /// Expects the whole text of the main source. Spans in it can locate the diagnostics that are left.
    /// </summary>
    public AnalyzerPackageFixBuilder ExpectSource(TestCode value)
    {
        return ExpectSource(ConsumerFile.MainSource, value);
    }

    /// <inheritdoc cref="ExpectSource(TestCode)"/>
    public AnalyzerPackageFixBuilder ExpectSource(string value)
    {
        return ExpectSource(TestCode.Create(value));
    }

    /// <summary>Expects the whole text of a source.</summary>
    public AnalyzerPackageFixBuilder ExpectSource(string path, TestCode value)
    {
        return Expect(current => current.WithSource(new ConsumerFile(path, value)));
    }

    /// <inheritdoc cref="ExpectSource(string, TestCode)"/>
    public AnalyzerPackageFixBuilder ExpectSource(string path, string value)
    {
        return ExpectSource(path, TestCode.Create(value));
    }

    /// <summary>Runs the consumer, and expects it to print the same as before all fixes.</summary>
    public AnalyzerPackageFixBuilder ExpectSameOutput()
    {
        return Expect(current => current with { HasSameOutput = true });
    }

    private protected override AnalyzerPackageFixBuilder Expect(
        Func<PackageTestPoint, PackageTestPoint> change)
    {
        point = change(point);
        return this;
    }

    private protected override AnalyzerPackageTest Build()
    {
        return previous with { Points = previous.Points.Add(point) };
    }
}
