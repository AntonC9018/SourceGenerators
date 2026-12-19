using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGeneration.Testing.LocalNuGet;

/// <summary>
/// A consumer in a temporary directory, which restores the tested packages from a local feed.
/// </summary>
public sealed class PackageConsumer
{
    private readonly DotNetCli _dotNet;
    private readonly CancellationToken _cancellationToken;

    internal PackageConsumer(
        DotNetCli dotNet,
        string directory,
        IReadOnlyDictionary<string, NuGetPackageFile> packages,
        CancellationToken cancellationToken)
    {
        _dotNet = dotNet;
        _cancellationToken = cancellationToken;
        Directory = directory;
        Packages = packages;
    }

    public string Directory { get; }

    /// <summary>The tested packages by id.</summary>
    public IReadOnlyDictionary<string, NuGetPackageFile> Packages { get; }

    public string GetPath(string relativePath)
    {
        return Path.Combine(Directory, relativePath);
    }

    /// <summary>
    /// Runs dotnet in <see cref="Directory"/>, isolated from the packages of this machine. The extra
    /// variables in <paramref name="environment"/> remove a variable if their value is null. Any exit
    /// code is accepted if <paramref name="expectedExitCode"/> is null.
    /// </summary>
    /// <exception cref="DotNetCommandFailedException">The exit code is another one.</exception>
    public async Task<DotNetCommandResult> RunDotNetAsync(
        IReadOnlyList<string> arguments,
        int? expectedExitCode = 0,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        var dotNet = environment is null
            ? _dotNet
            : _dotNet.WithEnvironment(environment);
        var result = await dotNet.ExecuteAsync(
            dotNet.ForArguments(arguments, Directory),
            _cancellationToken);
        if (expectedExitCode is not null && result.ExitCode != expectedExitCode)
        {
            throw new DotNetCommandFailedException(
                $"Expected exit code {expectedExitCode}, but got {result.ExitCode}.",
                result);
        }

        return result;
    }
}
