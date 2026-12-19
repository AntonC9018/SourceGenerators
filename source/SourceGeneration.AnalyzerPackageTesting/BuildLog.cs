using System;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace SourceGeneration.Testing;

/// <summary>Reads the SARIF 2.1 log that the compiler writes for the ErrorLog property.</summary>
internal static class BuildLog
{
    /// <summary>
    /// Reads the warnings and errors that are not suppressed. Under <c>-warnaserror</c> the compiler
    /// still logs a warning as a warning.
    /// </summary>
    public static ImmutableArray<ReportedDiagnostic> Read(string path, string projectDirectory)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        var diagnostics = ImmutableArray.CreateBuilder<ReportedDiagnostic>();
        foreach (var run in document.RootElement.GetProperty("runs").EnumerateArray())
        {
            foreach (var result in run.GetProperty("results").EnumerateArray())
            {
                if (!IsSuppressed(result) && ReadSeverity(result) is { } severity)
                {
                    diagnostics.Add(new ReportedDiagnostic(
                        result.GetProperty("ruleId").GetString()!,
                        severity,
                        ReadLocation(result, projectDirectory),
                        ReadMessage(result)));
                }
            }
        }

        return diagnostics.ToImmutable();
    }

    private static bool IsSuppressed(JsonElement result)
    {
        return result.TryGetProperty("suppressions", out var suppressions)
            && suppressions.GetArrayLength() != 0;
    }

    private static DiagnosticSeverity? ReadSeverity(JsonElement result)
    {
        var level = result.GetProperty("level").GetString();
        return level switch
        {
            "error" => DiagnosticSeverity.Error,
            "warning" => DiagnosticSeverity.Warning,
            "note" => null,
            _ => throw new InvalidDataException($"The compiler logged the unknown level '{level}'."),
        };
    }

    /// <summary>The compiler leaves out an empty message.</summary>
    private static string ReadMessage(JsonElement result)
    {
        return result.TryGetProperty("message", out var message)
            ? message.GetProperty("text").GetString()!
            : "";
    }

    private static FileSpan? ReadLocation(JsonElement result, string projectDirectory)
    {
        if (!result.TryGetProperty("locations", out var locations) || locations.GetArrayLength() == 0)
        {
            return null;
        }

        var location = locations[0].GetProperty("physicalLocation");
        var uri = new Uri(
            location.GetProperty("artifactLocation").GetProperty("uri").GetString()!,
            UriKind.RelativeOrAbsolute);
        var path = uri.IsAbsoluteUri
            ? Path.GetRelativePath(projectDirectory, uri.LocalPath)
            : uri.OriginalString;

        var region = location.GetProperty("region");
        var span = new LinePositionSpan(
            ReadPosition(region, "startLine", "startColumn"),
            ReadPosition(region, "endLine", "endColumn"));
        return new FileSpan(path.Replace('\\', '/'), span);
    }

    private static LinePosition ReadPosition(JsonElement region, string line, string column)
    {
        return new LinePosition(
            region.GetProperty(line).GetInt32() - 1,
            region.GetProperty(column).GetInt32() - 1);
    }
}
