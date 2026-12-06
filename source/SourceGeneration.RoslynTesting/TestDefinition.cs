using System.Collections.Immutable;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SourceGeneration.Testing;

/// <summary>
/// The sources, options and components of a test. A <see langword="null"/> project keeps the
/// defaults of Roslyn testing.
/// </summary>
internal sealed record TestDefinition(
    RoslynTestProject? Project,
    ImmutableArray<DiagnosticAnalyzer> Analyzers,
    ImmutableArray<CodeFixProvider> CodeFixes)
{
    public TestSource? Source { get; init; }

    public ImmutableArray<TestSource> AdditionalSources { get; init; } = [];

    public ImmutableArray<TestSource> ConfigFiles { get; init; } = [];
}

/// <summary>A file of a test. A <see langword="null"/> path selects Roslyn testing's default.</summary>
internal sealed record TestSource(string? Path, TestCode Code);
