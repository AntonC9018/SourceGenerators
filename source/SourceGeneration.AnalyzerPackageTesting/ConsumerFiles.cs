using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceGeneration.Testing.LocalNuGet;

namespace SourceGeneration.Testing;

/// <summary>Writes and reads the files of the consumer and its additional projects.</summary>
internal sealed class ConsumerFiles
{
    public const string ProjectName = "Consumer";

    private static readonly ImmutableHashSet<string> OutputDirectories = ["bin", "obj"];

    private readonly PackageTestDefinition definition;
    private readonly NuGetPackageFile package;
    private readonly string root;

    public ConsumerFiles(PackageTestDefinition definition, PackageConsumer consumer)
    {
        this.definition = definition;
        package = consumer.Packages.Values.Single();
        root = consumer.Directory;
        ProjectDirectory = Path.Combine(root, ProjectName);
        ProjectPath = GetProjectPath(ProjectName);
        BuildLogPath = Path.Combine(ProjectDirectory, "obj", "diagnostics.sarif");
    }

    public string ProjectDirectory { get; }

    public string ProjectPath { get; }

    /// <summary>The log of the last build, inside a directory which <see cref="Read"/> skips.</summary>
    public string BuildLogPath { get; }

    public void Write(IEnumerable<ConsumerFile> sources, bool isProgram)
    {
        WriteProject(
            ProjectName,
            [
                new XElement("OutputType", isProgram ? "Exe" : "Library"),
                new XElement("ErrorLog", BuildLogPath + ",version=2.1"),
                .. definition.BuildProperties.Select(
                    property => new XElement(property.Key, property.Value)),
            ],
            [
                new XElement(
                    "PackageReference",
                    new XAttribute("Include", package.Id),
                    new XAttribute("Version", package.Version)),
                .. definition.AdditionalProjects.Select(project => new XElement(
                    "ProjectReference",
                    new XAttribute("Include", GetProjectPath(project.Name)))),
            ]);
        foreach (var source in sources)
        {
            WriteFile(Path.Combine(ProjectDirectory, source.FilePath), source.Code.Text);
        }

        foreach (var project in definition.AdditionalProjects)
        {
            WriteProject(project.Name, properties: [], references: []);
            WriteFile(Path.Combine(root, project.Name, ConsumerFile.MainSource), project.Source);
        }

        WriteEditorConfig(static options => options);
    }

    public void WriteEditorConfig(Func<EditorConfigOptions, EditorConfigOptions> change)
    {
        var content = new StringBuilder("root = true\n");
        if (definition.EditorConfigEntry is { } entry)
        {
            content.Append(ReadText(entry)).Append('\n');
        }

        var options = EditorConfigOptions.Empty;
        if (definition.OnlyRules is { } onlyRules)
        {
            options = options
                .WithDefaultSeverity(ReportDiagnostic.Suppress)
                .WithSeverity(ReadConfiguredRules(), ReportDiagnostic.Suppress)
                .WithSeverity(onlyRules, ReportDiagnostic.Warn);
        }

        // Within one file the last value wins, so the options of the test come after the defaults.
        content.Append(options).Append(change(definition.Options));
        WriteFile(Path.Combine(ProjectDirectory, ".editorconfig"), content.ToString());
    }

    /// <summary>Reads every file by its path relative to the consumer project.</summary>
    public IReadOnlyDictionary<string, string> Read()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var project in new DirectoryInfo(root).EnumerateDirectories())
        {
            AddFiles(project, files);
        }

        return files;
    }

    private void AddFiles(DirectoryInfo directory, SortedDictionary<string, string> files)
    {
        if (OutputDirectories.Contains(directory.Name))
        {
            return;
        }

        foreach (var file in directory.EnumerateFiles())
        {
            var path = Path.GetRelativePath(ProjectDirectory, file.FullName).Replace('\\', '/');
            files.Add(path, File.ReadAllText(file.FullName).ReplaceLineEndings("\n"));
        }

        foreach (var child in directory.EnumerateDirectories())
        {
            AddFiles(child, files);
        }
    }

    /// <summary>
    /// Finds the rules that the configuration files of the package set one by one. The default
    /// severity in an <c>.editorconfig</c> does not change those.
    /// </summary>
    private IEnumerable<string> ReadConfiguredRules()
    {
        var configs = package.Entries
            .Where(entry => Path.GetExtension(entry) == ".globalconfig")
            .Select(entry => AnalyzerConfig.Parse(ReadText(entry), "/" + entry))
            .ToList();
        if (definition.EditorConfigEntry is { } editorConfig)
        {
            configs.Add(AnalyzerConfig.Parse(ReadText(editorConfig), "/.editorconfig"));
        }

        var set = AnalyzerConfigSet.Create(configs);
        return Read().Keys
            .SelectMany(path => set.GetOptionsForSourcePath("/" + path).TreeOptions.Keys)
            .Concat(set.GlobalConfigOptions.TreeOptions.Keys)
            .Distinct()
            .Order();
    }

    private string ReadText(string packageEntry)
    {
        return Encoding.UTF8.GetString(package.ReadEntry(packageEntry));
    }

    private void WriteProject(
        string name,
        IEnumerable<XElement> properties,
        IEnumerable<XElement> references)
    {
        var project = definition.Project;
        var document = new XElement(
            "Project",
            new XAttribute("Sdk", "Microsoft.NET.Sdk"),
            new XElement(
                "PropertyGroup",
                new XElement("TargetFramework", project.TargetFramework),
                new XElement("LangVersion", project.LanguageVersion.ToDisplayString()),
                new XElement("Nullable", project.Nullable.ToString().ToLowerInvariant()),
                properties),
            new XElement("ItemGroup", references));
        WriteFile(GetProjectPath(name), document.ToString());
    }

    private string GetProjectPath(string name)
    {
        return Path.Combine(root, name, name + ".csproj");
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
