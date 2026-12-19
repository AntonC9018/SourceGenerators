using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SourceGeneration.Testing.LocalNuGet;

internal sealed record PackageProject(string ProjectPath);

public sealed class PackageConsumptionTest
{
    internal PackageConsumptionTest(
        string name,
        IReadOnlyList<PackageProject> packages,
        IReadOnlyList<ConsumerFixture> consumers,
        bool allowsNuGetOrg)
    {
        Name = name;
        Packages = packages;
        Consumers = consumers;
        AllowsNuGetOrg = allowsNuGetOrg;
    }

    internal string Name { get; }

    internal IReadOnlyList<PackageProject> Packages { get; }

    internal IReadOnlyList<ConsumerFixture> Consumers { get; }

    internal bool AllowsNuGetOrg { get; }
}

internal sealed record CodeFixExpectation(
    string DiagnosticId,
    string SourcePath,
    string ExpectedSourcePath);

internal sealed record ConsumerFixture
{
    private ConsumerFixture(
        ConsumerFixtureKind kind,
        string path,
        string? mainProjectPath,
        RunOptions? run,
        CodeFixExpectation? codeFix)
    {
        Kind = kind;
        Path = path;
        MainProjectPath = mainProjectPath;
        Run = run;
        CodeFix = codeFix;
    }

    public string Path { get; }

    public string? MainProjectPath { get; }

    public RunOptions? Run { get; }

    public CodeFixExpectation? CodeFix { get; }

    public Func<PackageConsumer, Task>? Verify { get; init; }

    public IReadOnlyCollection<string> BlockedCommands { get; init; } = [];

    internal ConsumerFixtureKind Kind { get; }

    public static ConsumerFixture Empty(
        string name,
        Func<PackageConsumer, Task> verify)
    {
        return new ConsumerFixture(
            ConsumerFixtureKind.Empty,
            name,
            mainProjectPath: null,
            run: null,
            codeFix: null)
        {
            Verify = verify,
        };
    }

    public static ConsumerFixture SingleFile(
        string path,
        RunOptions? run = null)
    {
        return new ConsumerFixture(
            ConsumerFixtureKind.SingleFile,
            path,
            mainProjectPath: null,
            run,
            codeFix: null);
    }

    public static ConsumerFixture ProjectDirectory(
        string path,
        string? mainProjectPath = null,
        RunOptions? run = null,
        CodeFixExpectation? codeFix = null)
    {
        return new ConsumerFixture(
            ConsumerFixtureKind.ProjectDirectory,
            path,
            mainProjectPath,
            run,
            codeFix);
    }
}

internal sealed record RunOptions(
    int ExpectedExitCode = 0,
    string? StandardOutputContains = null,
    string? StandardErrorContains = null);

public sealed record LocalNuGetPackageTesterOptions
{
    public string Configuration { get; init; } = "Release";

    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>The environment variable that <see cref="PackageDirectory"/> defaults to.</summary>
    public const string PackageDirectoryVariable = "PACKAGE_TESTING_DIRECTORY";

    /// <summary>
    /// A directory of packages that are already built. If set, the tests use those exact files and
    /// never pack. A relative path starts at the repository root.
    /// </summary>
    public string? PackageDirectory { get; init; } =
        Environment.GetEnvironmentVariable(PackageDirectoryVariable);
}

internal enum ConsumerFixtureKind
{
    SingleFile,
    ProjectDirectory,
    Empty,
}
