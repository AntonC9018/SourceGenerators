using System.Collections.Generic;

namespace SourceGeneration.Testing.LocalNuGet;

public sealed record DotNetCommandResult(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    int ExitCode,
    string StandardOutput,
    string StandardError)
{
    public bool IsSuccess => ExitCode == 0;
}
