using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;

namespace SourceGeneration.Testing.LocalNuGet;

internal sealed class DotNetCli
{
    private readonly Command _baseCommand;
    private readonly string _configuration;
    private readonly TimeSpan _timeout;

    public DotNetCli(string configuration, TimeSpan timeout)
        : this(
            configuration,
            timeout,
            Cli.Wrap("dotnet")
                .AddEnvironmentVariables(new Dictionary<string, string?>
                {
                    ["DOTNET_NOLOGO"] = "1",
                    ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1",
                    ["MSBUILDDISABLENODEREUSE"] = "1",
                })
                .WithValidation(CommandResultValidation.None))
    {
    }

    private DotNetCli(string configuration, TimeSpan timeout, Command baseCommand)
    {
        _configuration = configuration;
        _timeout = timeout;
        _baseCommand = baseCommand;
    }

    public DotNetCli WithEnvironment(IReadOnlyDictionary<string, string?> variables)
    {
        return new DotNetCli(
            _configuration,
            _timeout,
            _baseCommand.AddEnvironmentVariables(variables));
    }

    public DotNetCommandBuilder ForArguments(
        IReadOnlyList<string> arguments,
        string workingDirectory)
    {
        var command = new DotNetCommandBuilder(
            _baseCommand.WithWorkingDirectory(workingDirectory));
        foreach (var argument in arguments)
        {
            command.Add(argument);
        }

        return command;
    }

    public DotNetTarget ForProject(
        string projectPath,
        string workingDirectory)
    {
        return CreateTarget(projectPath, workingDirectory, "--project");
    }

    public DotNetTarget ForFile(
        string filePath,
        string workingDirectory)
    {
        return CreateTarget(filePath, workingDirectory, "--file");
    }

    public async Task<DotNetCommandResult> ExecuteCheckedAsync(
        DotNetCommandBuilder command,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteAsync(command, cancellationToken);
        if (!result.IsSuccess)
        {
            throw new DotNetCommandFailedException(
                "dotnet command failed.",
                result);
        }

        return result;
    }

    public async Task<DotNetCommandResult> ExecuteAsync(
        DotNetCommandBuilder builder,
        CancellationToken cancellationToken)
    {
        var invocation = builder.Build();
        using var timeout = CancellationTokenSource
            .CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        try
        {
            var result = await invocation.Command
                .ExecuteBufferedAsync(timeout.Token);

            return new DotNetCommandResult(
                invocation.Command.TargetFilePath,
                invocation.Arguments,
                invocation.Command.WorkingDirPath,
                result.ExitCode,
                result.StandardOutput,
                result.StandardError);
        }
        catch (OperationCanceledException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();

            throw new TimeoutException(
                $"dotnet command timed out after {_timeout}. "
                + $"Command: {invocation.Command.TargetFilePath} {invocation.Command.Arguments}. "
                + $"Working directory: {invocation.Command.WorkingDirPath}.",
                exception);
        }
    }

    private DotNetTarget CreateTarget(
        string targetPath,
        string workingDirectory,
        string runTargetOption)
    {
        return new DotNetTarget(
            _baseCommand.WithWorkingDirectory(workingDirectory),
            targetPath,
            _configuration,
            runTargetOption);
    }
}

internal sealed class DotNetTarget
{
    private readonly Command _baseCommand;
    private readonly string _targetPath;
    private readonly string _configuration;
    private readonly string _runTargetOption;

    public DotNetTarget(
        Command baseCommand,
        string targetPath,
        string configuration,
        string runTargetOption)
    {
        _baseCommand = baseCommand;
        _targetPath = targetPath;
        _configuration = configuration;
        _runTargetOption = runTargetOption;
    }

    public DotNetCommandBuilder Build()
    {
        return CreateCommand("build");
    }

    public DotNetCommandBuilder Pack()
    {
        return CreateCommand("pack");
    }

    public DotNetCommandBuilder Run()
    {
        return CreateCommand("run", _runTargetOption);
    }

    public DotNetCommandBuilder GetProperty(string name)
    {
        return new DotNetCommandBuilder(_baseCommand)
            .Add("msbuild")
            .Add(_targetPath)
            .Add("-p:Configuration=" + _configuration)
            .Add("-getProperty:" + name);
    }

    public DotNetCommandBuilder FormatAnalyzers(string diagnosticId)
    {
        var command = _baseCommand.AddEnvironmentVariables(new Dictionary<string, string?>
        {
            ["Configuration"] = _configuration,
        });
        return new DotNetCommandBuilder(command)
            .Add("format")
            .Add("analyzers")
            .Add(_targetPath)
            .AddOption("--diagnostics", diagnosticId)
            .Add("--no-restore");
    }

    private DotNetCommandBuilder CreateCommand(
        string verb,
        string? targetOption = null)
    {
        var command = new DotNetCommandBuilder(_baseCommand)
            .Add(verb);

        if (targetOption is not null)
        {
            command.Add(targetOption);
        }

        return command
            .Add(_targetPath)
            .AddOption("--configuration", _configuration);
    }
}

internal sealed class DotNetCommandBuilder
{
    private readonly Command _baseCommand;
    private readonly List<string> _arguments = new();

    public DotNetCommandBuilder(Command baseCommand)
    {
        _baseCommand = baseCommand;
    }

    public DotNetCommandBuilder NoBuild()
    {
        return Add("--no-build");
    }

    public DotNetCommandBuilder NoCache()
    {
        return Add("--no-cache");
    }

    public DotNetCommandBuilder WarningsAsErrors(string diagnosticId)
    {
        return Add("-p:WarningsAsErrors=" + diagnosticId);
    }

    public DotNetCommandBuilder OutputTo(string path)
    {
        return AddOption("--output", path);
    }

    internal DotNetCommandBuilder Add(string argument)
    {
        _arguments.Add(argument);
        return this;
    }

    internal DotNetCommandBuilder AddOption(
        string option,
        string value)
    {
        return Add(option).Add(value);
    }

    internal DotNetInvocation Build()
    {
        var arguments = _arguments.ToArray();
        return new DotNetInvocation(
            _baseCommand.WithArguments(arguments),
            arguments);
    }
}

internal sealed record DotNetInvocation(
    Command Command,
    IReadOnlyList<string> Arguments);

internal static class CommandExtensions
{
    /// <summary>CliWrap's own method replaces the variables that were set before.</summary>
    public static Command AddEnvironmentVariables(
        this Command command,
        IReadOnlyDictionary<string, string?> variables)
    {
        var merged = new Dictionary<string, string?>(command.EnvironmentVariables);
        foreach (var (name, value) in variables)
        {
            merged[name] = value;
        }

        return command.WithEnvironmentVariables(merged);
    }
}
