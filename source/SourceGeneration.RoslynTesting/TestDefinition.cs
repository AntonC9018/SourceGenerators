using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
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
    public const string EditorConfigPath = "/.editorconfig";
    public const string GlobalConfigPath = "/.globalconfig";

    public TestSource? Source { get; init; }

    public ImmutableArray<TestSource> AdditionalSources { get; init; } = [];

    public ImmutableArray<TestSource> ConfigFiles { get; init; } = [];

    public ImmutableArray<KeyValuePair<string, string>> EditorConfigOptions { get; init; } = [];

    public ImmutableArray<KeyValuePair<string, string>> GlobalConfigOptions { get; init; } = [];

    /// <summary>The only source of each additional project.</summary>
    public ImmutableArray<TestSource> AdditionalProjects { get; init; } = [];

    public bool AllowsCompilerErrors { get; init; }

    /// <summary>
    /// Combines explicit config files with typed options so chained calls merge cleanly into
    /// <c>/.editorconfig</c> and <c>/.globalconfig</c>.
    /// </summary>
    public IEnumerable<(string Path, string Content)> BuildConfigFiles()
    {
        var merged = new Dictionary<string, StringBuilder>(StringComparer.Ordinal);
        var order = new List<string>();

        void AppendRaw(string path, string content)
        {
            if (!merged.TryGetValue(path, out var builder))
            {
                builder = new StringBuilder();
                merged.Add(path, builder);
                order.Add(path);
            }
            else if (builder.Length > 0 && builder[^1] != '\n')
            {
                builder.Append('\n');
            }

            builder.Append(content);
        }

        foreach (var config in ConfigFiles)
        {
            AppendRaw(config.Path!, config.Code.Source);
        }

        if (!EditorConfigOptions.IsEmpty)
        {
            var hasExisting = merged.ContainsKey(EditorConfigPath);
            var section = new StringBuilder();
            if (!hasExisting)
            {
                section.Append("root = true\n");
            }
            else
            {
                section.Append('\n');
            }

            section.Append("[*.cs]\n");
            foreach (var option in EditorConfigOptions)
            {
                section.Append(option.Key).Append(" = ").Append(option.Value).Append('\n');
            }

            AppendRaw(EditorConfigPath, section.ToString());
        }

        if (!GlobalConfigOptions.IsEmpty)
        {
            var hasExisting = merged.ContainsKey(GlobalConfigPath);
            var section = new StringBuilder();
            if (!hasExisting)
            {
                section.Append("is_global = true\n");
            }

            foreach (var option in GlobalConfigOptions)
            {
                section.Append(option.Key).Append(" = ").Append(option.Value).Append('\n');
            }

            AppendRaw(GlobalConfigPath, section.ToString());
        }

        return order.Select(path => (path, merged[path].ToString()));
    }
}

/// <summary>A file of a test. A <see langword="null"/> path selects Roslyn testing's default.</summary>
internal sealed record TestSource(string? Path, TestCode Code)
{
    /// <summary>Roslyn resolves configuration by absolute path.</summary>
    public static string Root(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return path.StartsWith('/') ? path : "/" + path;
    }
}
