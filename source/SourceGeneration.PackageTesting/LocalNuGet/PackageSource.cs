using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGeneration.Testing.LocalNuGet;

/// <summary>Puts the package of a project into the feed that consumers restore from.</summary>
internal interface IPackageSource
{
    Task AddToFeedAsync(
        DotNetTarget project,
        string feedPath,
        CancellationToken cancellationToken);
}

internal sealed class PackingPackageSource(DotNetCli dotNet) : IPackageSource
{
    public Task AddToFeedAsync(
        DotNetTarget project,
        string feedPath,
        CancellationToken cancellationToken)
    {
        return dotNet.ExecuteCheckedAsync(
            project.Pack().OutputTo(feedPath),
            cancellationToken);
    }
}

/// <summary>Uses the exact files of an earlier <c>dotnet pack</c> and never packs.</summary>
internal sealed class ExistingPackageSource(
    DotNetCli dotNet,
    string packageDirectory) : IPackageSource
{
    public async Task AddToFeedAsync(
        DotNetTarget project,
        string feedPath,
        CancellationToken cancellationToken)
    {
        var evaluation = await dotNet.ExecuteCheckedAsync(
            project.GetProperty("PackageId"),
            cancellationToken);
        var packageId = evaluation.StandardOutput.Trim();

        var matches = new List<string>();
        foreach (var path in PackageFiles.Enumerate(packageDirectory))
        {
            var package = await NuGetPackageFile.ReadAsync(path, cancellationToken);
            if (string.Equals(package.Id, packageId, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(path);
            }
        }

        if (matches.Count != 1)
        {
            var found = matches.Count == 0
                ? "none"
                : string.Join(", ", matches.Select(Path.GetFileName).Order(StringComparer.Ordinal));
            throw new InvalidOperationException(
                $"Expected one package '{packageId}' in '{packageDirectory}', but found {found}.");
        }

        File.Copy(matches[0], Path.Combine(feedPath, Path.GetFileName(matches[0])));
    }
}

internal static class PackageFiles
{
    public static IEnumerable<string> Enumerate(string directory)
    {
        return Directory
            .EnumerateFiles(directory, "*.nupkg")
            .Where(static path =>
                !path.EndsWith(".symbols.nupkg", StringComparison.OrdinalIgnoreCase));
    }
}
