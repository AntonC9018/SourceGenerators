using System.Threading.Tasks;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;

namespace SourceGeneration.Testing;

public static class AnalyzerTestBuilder
{
    public static AnalyzerTestBuilder<TAnalyzer, TVerifier> For<TAnalyzer, TVerifier>()
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TVerifier : IVerifier, new()
    {
        return new AnalyzerTestBuilder<TAnalyzer, TVerifier>();
    }
}

public sealed class AnalyzerTestBuilder<TAnalyzer, TVerifier>
    : RoslynTestBuilder<AnalyzerTestBuilder<TAnalyzer, TVerifier>>
    where TAnalyzer : DiagnosticAnalyzer, new()
    where TVerifier : IVerifier, new()
{
    public AnalyzerTestBuilder()
        : this(project: null)
    {
    }

    public AnalyzerTestBuilder(RoslynTestProject? project)
        : base(new TestDefinition(project, [new TAnalyzer()], CodeFixes: []))
    {
    }

    public async Task<TestOutcome> RunAsync()
    {
        var original = Original with { Diagnostics = Original.Diagnostics ?? [] };
        return await RoslynTest<TVerifier>.Create(Definition, [original]).RunToOutcomeAsync();
    }
}
