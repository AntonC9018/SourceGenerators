using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using SourceGeneration.Testing.LocalNuGet;

namespace SourceGeneration.Testing;

/// <summary>The tested package, and the project that consumes it.</summary>
internal sealed record PackageTestDefinition(
    string Name,
    string PackageProject,
    string CallerFilePath,
    LocalNuGetPackageTester? Tester)
{
    public ConsumerProject Project { get; init; } = ConsumerProject.Default;

    public bool AllowsNuGetOrg { get; init; }

    public ImmutableArray<AdditionalProject> AdditionalProjects { get; init; } = [];

    public ImmutableSortedDictionary<string, string> BuildProperties { get; init; } =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The only enabled rules, or <see langword="null"/> to keep those of the package.</summary>
    public ImmutableArray<string>? OnlyRules { get; init; }

    public EditorConfigOptions Options { get; init; } = EditorConfigOptions.Empty;

    /// <summary>The file of the package that starts the <c>.editorconfig</c>.</summary>
    public string? EditorConfigEntry { get; init; }
}

internal sealed record AdditionalProject(string Name, string Source);

/// <summary>A file in the directory of the consumer project.</summary>
internal sealed record ConsumerFile
{
    public const string MainSource = "Source.cs";

    public ConsumerFile(string path, TestCode code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(code);

        var normalized = path.Replace('\\', '/');
        var segments = normalized.Split('/').Where(segment => segment is not ("" or ".")).ToArray();
        if (Path.IsPathRooted(normalized) || segments.Length == 0 || segments.Contains(".."))
        {
            throw new ArgumentException($"'{path}' must be inside the consumer project.", nameof(path));
        }

        FilePath = string.Join('/', segments);
        Code = code.Parse();
    }

    public string FilePath { get; }

    public ParsedTestCode Code { get; }
}

/// <summary>A state of the consumer: the original, or the result of a fix.</summary>
internal sealed record PackageTestPoint
{
    /// <summary>The fix which leads here, or <see langword="null"/> for the original.</summary>
    public PackageFix? Fix { get; init; }

    /// <summary>The original sources, or the sources as a fix must leave them.</summary>
    public ImmutableArray<ConsumerFile> Sources { get; init; } = [];

    /// <summary>All warnings and errors, or <see langword="null"/> to not check them.</summary>
    public ImmutableArray<ExpectedDiagnostic>? Diagnostics { get; init; }

    public ImmutableArray<string> UnfixableRules { get; init; } = [];

    public bool HasConfigurableSeverity { get; init; }

    /// <summary>What the program prints, or <see langword="null"/> to not check it.</summary>
    public string? Output { get; init; }

    public bool HasSameOutput { get; init; }

    public bool ChecksOutput => Output is not null || HasSameOutput;

    public PackageTestPoint WithSource(ConsumerFile file)
    {
        if (Sources.Any(source => source.FilePath == file.FilePath))
        {
            throw new InvalidOperationException($"The source '{file.FilePath}' is declared twice.");
        }

        return this with { Sources = Sources.Add(file) };
    }

    public PackageTestPoint WithDiagnostics(IEnumerable<ExpectedDiagnostic> expected)
    {
        return this with { Diagnostics = (Diagnostics ?? []).AddRange(expected) };
    }

    /// <summary>
    /// Locates the declared diagnostics, including those in the sources. Returns
    /// <see langword="null"/> if nothing is declared.
    /// </summary>
    public ImmutableArray<DiagnosticPattern>? LocateDiagnostics()
    {
        var marked = Sources.SelectMany(source => source.Code.Diagnostics.Select(
            diagnostic => new DiagnosticPattern(
                diagnostic.Id,
                diagnostic.Severity,
                new FileSpan(source.FilePath, diagnostic.Span))));
        var all = (Diagnostics ?? [])
            .Select(Locate)
            .Concat(marked)
            .ToImmutableArray();
        return Diagnostics is null && all.IsEmpty ? null : all;
    }

    private DiagnosticPattern Locate(ExpectedDiagnostic expected)
    {
        if (expected.Span is null)
        {
            return new DiagnosticPattern(expected.Id, expected.Severity, Location: null);
        }

        foreach (var source in Sources)
        {
            if (source.Code.Find(expected.Span) is { } span)
            {
                return new DiagnosticPattern(
                    expected.Id,
                    expected.Severity,
                    new FileSpan(source.FilePath, span));
            }
        }

        throw new InvalidOperationException(
            $"No source declared at this point has the span '{expected.Span.Text}'.");
    }
}

/// <summary>A run of the analyzer fixes for these rules.</summary>
internal sealed record PackageFix(ImmutableArray<string> Rules, bool FormatsWhitespace);

internal sealed record ExpectedDiagnostic
{
    public ExpectedDiagnostic(string id, DiagnosticSeverity? severity, TestSpan? span)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (severity < DiagnosticSeverity.Warning)
        {
            throw new ArgumentException(
                "A package test only checks warnings and errors.",
                nameof(severity));
        }

        Id = id;
        Severity = severity;
        Span = span;
    }

    public string Id { get; }

    public DiagnosticSeverity? Severity { get; }

    public TestSpan? Span { get; }
}
