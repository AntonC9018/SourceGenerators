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
            if (config.Path == GlobalConfigPath && merged.ContainsKey(GlobalConfigPath))
            {
                MergeGlobalConfig(merged[GlobalConfigPath], config.Code.Source);
            }
            else
            {
                AppendRaw(config.Path!, config.Code.Source);
            }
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
            var properties = new StringBuilder();
            foreach (var option in GlobalConfigOptions)
            {
                properties.Append(option.Key).Append(" = ").Append(option.Value).Append('\n');
            }

            if (!merged.TryGetValue(GlobalConfigPath, out var existing))
            {
                AppendRaw(GlobalConfigPath, "is_global = true\n" + properties);
            }
            else
            {
                var content = existing.ToString();
                var insertAt = FindFirstSectionOffset(content);
                var headerEnd = insertAt < 0 ? content.Length : insertAt;
                var needsIsGlobal = !HasIsGlobalDeclaration(content.AsSpan(0, headerEnd));
                var block = needsIsGlobal ? "is_global = true\n" + properties : properties.ToString();
                if (insertAt < 0)
                {
                    AppendRaw(GlobalConfigPath, block);
                }
                else
                {
                    var prefix = insertAt > 0 && content[insertAt - 1] != '\n' ? "\n" : "";
                    existing.Insert(insertAt, prefix + block);
                }
            }
        }

        return order.Select(path => (path, merged[path].ToString()));
    }

    private static void MergeGlobalConfig(StringBuilder existing, string incoming)
    {
        var incomingSection = FindFirstSectionOffset(incoming);
        var incomingHeader = incomingSection < 0 ? incoming : incoming[..incomingSection];
        var incomingTail = incomingSection < 0 ? "" : incoming[incomingSection..];

        if (!string.IsNullOrWhiteSpace(incomingHeader))
        {
            var current = existing.ToString();
            var existingSection = FindFirstSectionOffset(current);
            var existingHeaderEnd = existingSection < 0 ? current.Length : existingSection;
            var alreadyGlobal = HasIsGlobalDeclaration(current.AsSpan(0, existingHeaderEnd));

            var filteredHeader = new StringBuilder();
            foreach (var rawLine in incomingHeader.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (alreadyGlobal && IsIsGlobalLine(line.AsSpan()))
                {
                    continue;
                }

                filteredHeader.Append(line).Append('\n');
            }

            if (filteredHeader.Length > 0)
            {
                if (existingSection < 0)
                {
                    if (existing.Length > 0 && existing[^1] != '\n')
                    {
                        existing.Append('\n');
                    }

                    existing.Append(filteredHeader);
                }
                else
                {
                    var prefix = existingSection > 0 && current[existingSection - 1] != '\n' ? "\n" : "";
                    existing.Insert(existingSection, prefix + filteredHeader);
                }
            }
        }

        if (incomingTail.Length > 0)
        {
            if (existing.Length > 0 && existing[^1] != '\n')
            {
                existing.Append('\n');
            }

            existing.Append(incomingTail);
        }
    }

    private static bool IsIsGlobalLine(ReadOnlySpan<char> line)
    {
        var trimmed = line.Trim();
        var equals = trimmed.IndexOf('=');
        return equals > 0 && trimmed.Slice(0, equals).Trim().Equals("is_global", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasIsGlobalDeclaration(ReadOnlySpan<char> header)
    {
        var index = 0;
        while (index < header.Length)
        {
            var lineStart = index;
            var relativeEnd = header.Slice(index).IndexOf('\n');
            var lineEnd = relativeEnd < 0 ? header.Length : index + relativeEnd;
            if (IsIsGlobalLine(header.Slice(lineStart, lineEnd - lineStart)))
            {
                return true;
            }

            index = lineEnd + 1;
        }

        return false;
    }

    private static int FindFirstSectionOffset(string content)
    {
        var index = 0;
        while (index < content.Length)
        {
            var lineStart = index;
            var lineEnd = content.IndexOf('\n', index);
            if (lineEnd < 0)
            {
                lineEnd = content.Length;
            }

            var line = content.AsSpan(lineStart, lineEnd - lineStart).Trim();
            if (line.Length > 0 && line[0] == '[')
            {
                return lineStart;
            }

            index = lineEnd + 1;
        }

        return -1;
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
