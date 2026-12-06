using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;

namespace SourceGeneration.Testing;

/// <summary>The source at the end of a test: the original, or the result of the last fix.</summary>
public sealed class TestOutcome
{
    private readonly string? originalOutput;

    internal TestOutcome(
        Document document,
        string text,
        ImmutableArray<Diagnostic> diagnostics,
        ImmutableArray<Diagnostic> compilerErrors,
        string? originalOutput)
    {
        Document = document;
        Text = text;
        Diagnostics = diagnostics;
        CompilerErrors = compilerErrors;
        this.originalOutput = originalOutput;
    }

    /// <summary>The main document. Its project holds the additional sources.</summary>
    public Document Document { get; }

    /// <summary>The text of the main document.</summary>
    public string Text { get; }

    /// <summary>The remaining analyzer diagnostics.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    /// <summary>Compiler errors and nullability warnings.</summary>
    public ImmutableArray<Diagnostic> CompilerErrors { get; }

    /// <summary>What the original source returned, if the chain compared outputs.</summary>
    public string OriginalOutput => originalOutput
        ?? throw new InvalidOperationException("Declare ExpectSameOutput() to run the original source.");

    /// <summary>The text of a file in the main or an additional project.</summary>
    public async Task<string> GetTextAsync(string path)
    {
        var file = TestSource.Root(path);
        var matches = Document.Project.Solution.Projects
            .SelectMany(project => project.Documents)
            .Where(candidate => candidate.FilePath == path || candidate.FilePath == file)
            .ToArray();
        if (matches.Length == 0)
        {
            throw new InvalidOperationException($"No document named '{path}' exists in the test solution.");
        }

        if (matches.Length > 1)
        {
            var projects = string.Join(", ", matches.Select(candidate => $"'{candidate.Project.Name}'"));
            throw new InvalidOperationException(
                $"Multiple projects contain '{path}' ({projects}). Pass the project name to GetTextAsync(projectName, path).");
        }

        return (await matches[0].GetTextAsync()).ToString();
    }

    /// <summary>The text of a file in a specific project.</summary>
    public async Task<string> GetTextAsync(string projectName, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);

        var file = TestSource.Root(path);
        var project = Document.Project.Solution.Projects
            .Single(candidate => candidate.Name == projectName);
        var document = project.Documents
            .Single(candidate => candidate.FilePath == path || candidate.FilePath == file);
        return (await document.GetTextAsync()).ToString();
    }
}
