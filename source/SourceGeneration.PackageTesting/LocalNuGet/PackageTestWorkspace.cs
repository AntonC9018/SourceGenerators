using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NuGet.Configuration;

namespace SourceGeneration.Testing.LocalNuGet;

internal sealed class PackageTestWorkspace : IDisposable
{
    private const string LocalSourceName = "local";
    private const string NuGetOrgSourceName = "nuget.org";

    private bool _deleteOnDispose = true;

    private PackageTestWorkspace(string rootPath)
    {
        RootPath = rootPath;
        FeedPath = Path.Combine(rootPath, "feed");
        GlobalPackagesPath = Path.Combine(rootPath, "global-packages");
        ConsumersPath = Path.Combine(rootPath, "consumers");

        Directory.CreateDirectory(FeedPath);
        Directory.CreateDirectory(GlobalPackagesPath);
        Directory.CreateDirectory(ConsumersPath);
    }

    public string RootPath { get; }

    public string FeedPath { get; }

    public string GlobalPackagesPath { get; }

    public string ConsumersPath { get; }

    public static PackageTestWorkspace Create(string testName)
    {
        var rootPath = Path.Combine(
            Path.GetTempPath(),
            "SourceGeneration.PackageIntegration",
            $"{SanitizeFileName(testName)}-{Guid.NewGuid():N}");

        return new PackageTestWorkspace(rootPath);
    }

    /// <summary>
    /// The variables that isolate a consumer. NUGET_PACKAGES wins over NuGet.Config, so it has to be
    /// set here too.
    /// </summary>
    public IReadOnlyDictionary<string, string?> CreateEnvironment(
        IReadOnlyCollection<string> blockedCommands)
    {
        var environment = new Dictionary<string, string?>
        {
            ["NUGET_PACKAGES"] = GlobalPackagesPath,
        };
        if (blockedCommands.Count != 0)
        {
            const string pathVariable = "PATH";
            environment[pathVariable] = CommandBlocker.CreatePath(
                Environment.GetEnvironmentVariable(pathVariable) ?? string.Empty,
                blockedCommands,
                stubDirectory: Path.Combine(RootPath, $"blocked-commands-{Guid.NewGuid():N}"));
        }

        return environment;
    }

    public string CreateConsumerDirectory(string fixturePath)
    {
        var fixtureName = SanitizeFileName(
            Path.GetFileNameWithoutExtension(fixturePath));
        var directoryName = $"{fixtureName}-{Guid.NewGuid():N}";
        var path = Path.Combine(ConsumersPath, directoryName);
        Directory.CreateDirectory(path);
        return path;
    }

    public void WriteNuGetConfig(
        string consumerDirectory,
        IEnumerable<string> testedPackageIds,
        bool allowsNuGetOrg)
    {
        const string fileName = "NuGet.Config";

        // Settings fills a missing file with nuget.org, in front of the clear below.
        File.WriteAllText(
            Path.Combine(consumerDirectory, fileName),
            "<configuration />");
        var settings = new Settings(consumerDirectory, fileName);
        settings.AddOrUpdate(
            ConfigurationConstants.Config,
            new AddItem(
                ConfigurationConstants.GlobalPackagesFolder,
                GlobalPackagesPath));
        settings.AddOrUpdate(
            ConfigurationConstants.PackageSources,
            new ClearItem());
        settings.AddOrUpdate(
            ConfigurationConstants.PackageSources,
            new SourceItem(LocalSourceName, FeedPath));

        // A fallback folder of the machine could supply another build of the tested version.
        settings.AddOrUpdate(
            ConfigurationConstants.FallbackPackageFolders,
            new ClearItem());

        // Without a mapping of its own, the consumer would inherit the one of the machine.
        settings.AddOrUpdate(
            ConfigurationConstants.PackageSourceMapping,
            new ClearItem());
        settings.AddOrUpdate(
            ConfigurationConstants.PackageSourceMapping,
            new PackageSourceMappingSourceItem(
                LocalSourceName,
                testedPackageIds.Select(static id => new PackagePatternItem(id))));
        if (allowsNuGetOrg)
        {
            settings.AddOrUpdate(
                ConfigurationConstants.PackageSources,
                new SourceItem(NuGetOrgSourceName, "https://api.nuget.org/v3/index.json"));
            settings.AddOrUpdate(
                ConfigurationConstants.PackageSourceMapping,
                new PackageSourceMappingSourceItem(
                    NuGetOrgSourceName,
                    [new PackagePatternItem("*")]));
        }

        settings.SaveToDisk();
    }

    public void Preserve()
    {
        _deleteOnDispose = false;
    }

    public void Dispose()
    {
        if (!_deleteOnDispose)
        {
            return;
        }

        _deleteOnDispose = false;
        try
        {
            Directory.Delete(RootPath, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string SanitizeFileName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "fixture";
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(invalidChars.Contains(character) ? '_' : character);
        }

        return builder.ToString();
    }
}
