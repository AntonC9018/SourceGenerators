using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SourceGeneration.Testing.LocalNuGet;

public sealed class PackageConsumptionTestBuilder
{
    private readonly string _name;
    private readonly List<PackageProject> _packages = new();
    private readonly List<ConsumerFixture> _consumers = new();
    private bool _allowsNuGetOrg;

    public PackageConsumptionTestBuilder(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
    }

    public PackageConsumptionTestBuilder AddPackage(string projectPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        _packages.Add(new PackageProject(projectPath));
        return this;
    }

    /// <summary>
    /// Lets consumers restore other packages from nuget.org. The tested packages still come only from
    /// the local feed.
    /// </summary>
    public PackageConsumptionTestBuilder AllowNuGetOrg()
    {
        _allowsNuGetOrg = true;
        return this;
    }

    public PackageConsumptionTestBuilder AddSingleFileConsumer(
        string path,
        Action<ConsumerFixtureBuilder>? configure = null)
    {
        return AddConsumer(ConsumerFixtureKind.SingleFile, path, configure);
    }

    public PackageConsumptionTestBuilder AddProjectConsumer(
        string path,
        Action<ConsumerFixtureBuilder>? configure = null)
    {
        return AddConsumer(ConsumerFixtureKind.ProjectDirectory, path, configure);
    }

    /// <summary>
    /// Adds a consumer directory which has only the NuGet configuration and <c>global.json</c>.
    /// <paramref name="verify"/> writes the project and checks it.
    /// </summary>
    public PackageConsumptionTestBuilder AddEmptyConsumer(
        string name,
        Func<PackageConsumer, Task> verify)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(verify);
        _consumers.Add(ConsumerFixture.Empty(name, verify));
        return this;
    }

    public PackageConsumptionTest Build()
    {
        return new PackageConsumptionTest(
            _name,
            _packages.ToArray(),
            _consumers.ToArray(),
            _allowsNuGetOrg);
    }

    private PackageConsumptionTestBuilder AddConsumer(
        ConsumerFixtureKind kind,
        string path,
        Action<ConsumerFixtureBuilder>? configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var builder = new ConsumerFixtureBuilder(kind, path);
        configure?.Invoke(builder);
        _consumers.Add(builder.Build());
        return this;
    }
}

public sealed class ConsumerFixtureBuilder
{
    private readonly ConsumerFixtureKind _kind;
    private readonly string _path;
    private string? _mainProjectPath;
    private RunOptions? _run;
    private CodeFixExpectation? _codeFix;
    private Func<PackageConsumer, Task>? _verify;
    private readonly List<string> _blockedCommands = new();

    internal ConsumerFixtureBuilder(ConsumerFixtureKind kind, string path)
    {
        _kind = kind;
        _path = path;
    }

    public ConsumerFixtureBuilder WithMainProject(string path)
    {
        RequireProjectDirectory();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _mainProjectPath = path;
        return this;
    }

    public ConsumerFixtureBuilder ExpectRun(
        int exitCode = 0,
        string? standardOutputContains = null,
        string? standardErrorContains = null)
    {
        _run = new RunOptions(
            exitCode,
            standardOutputContains,
            standardErrorContains);
        return this;
    }

    public ConsumerFixtureBuilder ExpectCodeFix(
        string diagnosticId,
        string sourcePath,
        string expectedSourcePath)
    {
        RequireProjectDirectory();
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSourcePath);
        _codeFix = new CodeFixExpectation(
            diagnosticId,
            sourcePath,
            expectedSourcePath);
        return this;
    }

    /// <summary>
    /// Replaces the default build with steps of your own. The temporary directory is kept when they
    /// throw.
    /// </summary>
    public ConsumerFixtureBuilder Verify(Func<PackageConsumer, Task> verify)
    {
        ArgumentNullException.ThrowIfNull(verify);
        _verify = verify;
        return this;
    }

    /// <summary>
    /// Makes commands fail or disappear, to show that the package does not need them.
    /// </summary>
    public ConsumerFixtureBuilder BlockCommands(params string[] commands)
    {
        foreach (var command in commands)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(command);
            _blockedCommands.Add(command);
        }

        return this;
    }

    internal ConsumerFixture Build()
    {
        if (_verify is not null && (_run is not null || _codeFix is not null))
        {
            throw new InvalidOperationException(
                "Verify replaces the default steps, so it cannot be combined with ExpectRun "
                + "or ExpectCodeFix.");
        }

        var fixture = _kind switch
        {
            ConsumerFixtureKind.SingleFile => ConsumerFixture.SingleFile(_path, _run),
            ConsumerFixtureKind.ProjectDirectory => ConsumerFixture.ProjectDirectory(
                _path,
                _mainProjectPath,
                _run,
                _codeFix),
            _ => throw new ArgumentOutOfRangeException(nameof(_kind)),
        };

        return fixture with
        {
            Verify = _verify,
            BlockedCommands = _blockedCommands,
        };
    }

    private void RequireProjectDirectory()
    {
        if (_kind != ConsumerFixtureKind.ProjectDirectory)
        {
            throw new InvalidOperationException(
                "This option requires a project-directory consumer.");
        }
    }
}
