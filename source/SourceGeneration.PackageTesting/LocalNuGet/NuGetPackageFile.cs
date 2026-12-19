using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace SourceGeneration.Testing.LocalNuGet;

/// <summary>A .nupkg on disk, with its metadata and the names of the files in it.</summary>
public sealed class NuGetPackageFile
{
    private NuGetPackageFile(
        string path,
        string id,
        string version,
        XElement metadata,
        IReadOnlyCollection<string> entries)
    {
        Path = path;
        Id = id;
        Version = version;
        Entries = entries;

        LicenseExpression = Child(metadata, "license") is { } license
            && license.Attribute("type")?.Value == "expression"
                ? license.Value.Trim()
                : null;
        Readme = Child(metadata, "readme")?.Value.Trim();

        var repository = Child(metadata, "repository");
        RepositoryUrl = repository?.Attribute("url")?.Value;
        RepositoryCommit = repository?.Attribute("commit")?.Value;

        Dependencies = metadata
            .Descendants()
            .Where(static element => element.Name.LocalName == "dependency")
            .Select(static element => new NuGetPackageDependency(
                Id: RequiredAttribute(element, "id"),
                VersionRange: element.Attribute("version")?.Value,
                TargetFramework: element.Parent?.Attribute("targetFramework")?.Value))
            .ToArray();
    }

    public string Path { get; }

    public string Id { get; }

    public string Version { get; }

    public string? LicenseExpression { get; }

    public string? Readme { get; }

    public string? RepositoryUrl { get; }

    public string? RepositoryCommit { get; }

    public IReadOnlyList<NuGetPackageDependency> Dependencies { get; }

    /// <summary>Paths inside the package, with forward slashes.</summary>
    public IReadOnlyCollection<string> Entries { get; }

    public static async Task<NuGetPackageFile> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await using var packageStream = OpenRead(path);
        using var archive = new ZipArchive(packageStream, ZipArchiveMode.Read);
        var entries = archive
            .Entries
            .Select(static entry => entry.FullName)
            .ToHashSet(StringComparer.Ordinal);
        var nuspecNames = entries
            .Where(static name =>
                !name.Contains('/')
                && name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (nuspecNames.Length != 1)
        {
            throw new InvalidOperationException(
                $"Package '{path}' must contain one .nuspec file, but has {nuspecNames.Length}.");
        }

        await using var nuspecStream = archive.GetEntry(nuspecNames[0])!.Open();
        var document = await XDocument.LoadAsync(
            nuspecStream,
            LoadOptions.None,
            cancellationToken);
        var metadata = document.Root is { } root ? Child(root, "metadata") : null;
        var id = metadata is null ? null : Child(metadata, "id")?.Value;
        var version = metadata is null ? null : Child(metadata, "version")?.Value;

        if (metadata is null
            || string.IsNullOrWhiteSpace(id)
            || string.IsNullOrWhiteSpace(version))
        {
            throw new InvalidOperationException(
                $"Package '{path}' has an invalid .nuspec file.");
        }

        return new NuGetPackageFile(path, id, version, metadata, entries);
    }

    /// <summary>Reads one file of the package.</summary>
    public byte[] ReadEntry(string entryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPath);

        using var archive = ZipFile.OpenRead(Path);
        var entry = archive.GetEntry(entryPath)
            ?? throw new FileNotFoundException(
                $"Package '{Path}' does not contain '{entryPath}'.",
                entryPath);
        using var stream = entry.Open();
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private static XElement? Child(XElement parent, string name)
    {
        return parent
            .Elements()
            .FirstOrDefault(element => element.Name.LocalName == name);
    }

    private static string RequiredAttribute(XElement element, string name)
    {
        return element.Attribute(name)?.Value
            ?? throw new InvalidOperationException(
                $"A .nuspec <{element.Name.LocalName}> has no '{name}'.");
    }

    private static FileStream OpenRead(string path)
    {
        return new FileStream(
            path,
            new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous,
            });
    }
}

public sealed record NuGetPackageDependency(
    string Id,
    string? VersionRange,
    string? TargetFramework);
