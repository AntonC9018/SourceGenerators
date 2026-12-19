using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace SourceGeneration.Testing;

/// <summary>
/// Options of C# files in an <c>.editorconfig</c>. The last value of a key wins. Instances are
/// immutable.
/// </summary>
public sealed class EditorConfigOptions
{
    private readonly ImmutableArray<KeyValuePair<string, string>> entries;

    private EditorConfigOptions(ImmutableArray<KeyValuePair<string, string>> entries)
    {
        this.entries = entries;
    }

    public static EditorConfigOptions Empty { get; } = new([]);

    public bool IsEmpty => entries.IsEmpty;

    public EditorConfigOptions With(string key, string value)
    {
        return new EditorConfigOptions(entries.Add(CreateEntry(key, value)));
    }

    /// <summary>Sets an option of one rule: <c>dotnet_code_quality.{rule.Id}.{name}</c>.</summary>
    public EditorConfigOptions With(DiagnosticDescriptor rule, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ValidateKey(name, nameof(name));

        return With($"dotnet_code_quality.{rule.Id}.{name}", value);
    }

    public EditorConfigOptions WithSeverity(string diagnosticId, ReportDiagnostic severity)
    {
        ValidateKey(diagnosticId, nameof(diagnosticId));

        return With($"dotnet_diagnostic.{diagnosticId}.severity", FormatSeverity(severity));
    }

    public EditorConfigOptions WithSeverity(
        IEnumerable<string> diagnosticIds,
        ReportDiagnostic severity)
    {
        ArgumentNullException.ThrowIfNull(diagnosticIds);

        return diagnosticIds.Aggregate(this, (options, id) => options.WithSeverity(id, severity));
    }

    /// <summary>
    /// Sets the severity of every analyzer rule that has no severity of its own in any config file.
    /// </summary>
    public EditorConfigOptions WithDefaultSeverity(ReportDiagnostic severity)
    {
        return With("dotnet_analyzer_diagnostic.severity", FormatSeverity(severity));
    }

    /// <summary>Formats the options as a section for C# files.</summary>
    public override string ToString()
    {
        var section = new StringBuilder("[*.cs]\n");
        foreach (var (key, value) in entries)
        {
            section.Append(key).Append(" = ").Append(value).Append('\n');
        }

        return section.ToString();
    }

    internal static KeyValuePair<string, string> CreateEntry(string key, string value)
    {
        ValidateKey(key, nameof(key));
        ArgumentNullException.ThrowIfNull(value);
        if (value.AsSpan().ContainsAny('\r', '\n'))
        {
            throw new ArgumentException("Configuration value cannot contain line breaks.", nameof(value));
        }

        return new KeyValuePair<string, string>(key, value);
    }

    private static string FormatSeverity(ReportDiagnostic severity)
    {
        return severity switch
        {
            ReportDiagnostic.Default => "default",
            ReportDiagnostic.Error => "error",
            ReportDiagnostic.Warn => "warning",
            ReportDiagnostic.Info => "suggestion",
            ReportDiagnostic.Hidden => "silent",
            ReportDiagnostic.Suppress => "none",
            _ => throw new ArgumentOutOfRangeException(
                nameof(severity),
                severity,
                "Unsupported diagnostic severity."),
        };
    }

    private static void ValidateKey(string value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (value.AsSpan().ContainsAny("\r\n=#;[]"))
        {
            throw new ArgumentException("Configuration key contains invalid characters.", paramName);
        }
    }
}
