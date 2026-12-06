using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace SourceGeneration.Testing;

/// <summary>The source after the last fix of a <see cref="CodeFixChain{TVerifier}"/>.</summary>
public sealed class CodeFixOutcome
{
    private readonly string? originalOutput;

    internal CodeFixOutcome(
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
}
