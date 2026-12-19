using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SourceGeneration.Testing.LocalNuGet;

public sealed partial record DotNetCommandResult(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    int ExitCode,
    string StandardOutput,
    string StandardError)
{
    public bool IsSuccess => ExitCode == 0;

    /// <summary>
    /// Finds the warnings and errors that name a place in a source file. The build prints each one
    /// again in its summary, so the result is a set.
    /// </summary>
    public IReadOnlySet<SourceDiagnostic> ParseDiagnostics()
    {
        // dotnet format writes its findings to the error stream.
        return DiagnosticRegex()
            .Matches(StandardOutput + "\n" + StandardError)
            .Select(static match => new SourceDiagnostic(
                FileName: match.Groups["file"].Value,
                Line: ParseNumber(match.Groups["line"]),
                Column: ParseNumber(match.Groups["column"]),
                IsError: match.Groups["severity"].ValueSpan is "error",
                Id: match.Groups["id"].Value))
            .ToHashSet();
    }

    private static int ParseNumber(Group group)
    {
        return int.Parse(group.ValueSpan, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(
        @"(?<file>[^/\\\r\n]+)\((?<line>\d+),(?<column>\d+)\): (?<severity>warning|error) (?<id>\w+):",
        RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticRegex();
}

public sealed record SourceDiagnostic(
    string FileName,
    int Line,
    int Column,
    bool IsError,
    string Id);
