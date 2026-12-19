using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGeneration.Testing.LocalNuGet;

/// <summary>Supplies the package of a project.</summary>
internal interface IPackageSource
{
    Task<PackageContent> GetPackageAsync(
        string projectPath,
        CancellationToken cancellationToken);
}

internal sealed record PackageContent(string FileName, byte[] Bytes);

/// <summary>
/// Packs each project once per process, so every test of a run checks the same package.
/// </summary>
internal sealed class PackingPackageSource(
    DotNetCli dotNet,
    string configuration,
    string repositoryRoot) : IPackageSource
{
    // Packing two projects at once could write the output of a shared dependency twice.
    private static readonly SemaphoreSlim PackLock = new(1);

    private static readonly Dictionary<PackKey, PackageContent> Packages = new();

    public async Task<PackageContent> GetPackageAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        var key = new PackKey(repositoryRoot, projectPath, configuration);
        await PackLock.WaitAsync(cancellationToken);
        try
        {
            if (!Packages.TryGetValue(key, out var package))
            {
                package = await PackAsync(projectPath, cancellationToken);
                Packages.Add(key, package);
            }

            return package;
        }
        finally
        {
            PackLock.Release();
        }
    }

    /// <summary>The root counts too: its <c>global.json</c> selects the SDK that packs.</summary>
    private readonly record struct PackKey(
        string RepositoryRoot,
        string ProjectPath,
        string Configuration);

    private async Task<PackageContent> PackAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        var output = Directory.CreateTempSubdirectory("SourceGeneration.PackageTesting-");
        try
        {
            await dotNet.ExecuteCheckedAsync(
                dotNet.ForProject(projectPath, repositoryRoot).Pack().OutputTo(output.FullName),
                cancellationToken);

            var paths = PackageFiles.Enumerate(output.FullName).ToArray();
            if (paths.Length != 1)
            {
                throw new InvalidOperationException(
                    $"Expected '{projectPath}' to produce exactly one .nupkg, "
                    + $"but found {paths.Length}.");
            }

            return await PackageFiles.ReadAsync(paths[0], cancellationToken);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}

/// <summary>Uses the exact files of an earlier <c>dotnet pack</c> and never packs.</summary>
internal sealed class ExistingPackageSource(
    DotNetCli dotNet,
    string repositoryRoot,
    string packageDirectory) : IPackageSource
{
    public async Task<PackageContent> GetPackageAsync(
        string projectPath,
        CancellationToken cancellationToken)
    {
        var evaluation = await dotNet.ExecuteCheckedAsync(
            dotNet.ForProject(projectPath, repositoryRoot).GetProperty("PackageId"),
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

        return await PackageFiles.ReadAsync(matches[0], cancellationToken);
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

    public static async Task<PackageContent> ReadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        return new PackageContent(
            Path.GetFileName(path),
            await File.ReadAllBytesAsync(path, cancellationToken));
    }
}
