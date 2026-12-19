using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using SourceGeneration.Testing.LocalNuGet;

namespace SourceGeneration.Testing;

/// <summary>Builds, fixes and runs the consumer, and compares it with the expectations.</summary>
internal sealed class AnalyzerPackageTestRun(
    PackageTestDefinition definition,
    PackageConsumer consumer,
    ConsumerFiles files,
    ImmutableArray<PackageTestPoint> points)
{
    private const string WarningsAsErrors = "-warnaserror";

    /// <summary>
    /// One pass applies one kind of fix per rule, so several can be needed. More than this means that
    /// fixes undo each other.
    /// </summary>
    private const int MaxFixPasses = 10;

    /// <summary>
    /// dotnet format applies the kind of fix that the first diagnostic offers. With several
    /// processors the analyzers report in a random order, so the fixed source would vary.
    /// </summary>
    private static readonly ImmutableDictionary<string, string?> RepeatableOrder =
        ImmutableDictionary<string, string?>.Empty.Add("DOTNET_PROCESSOR_COUNT", "1");

    private readonly PackageTestPoint original = points[0];
    private string originalOutput = "";

    public async Task VerifyOriginalAsync()
    {
        files.Write(original.Sources, isProgram: points.Any(point => point.ChecksOutput));
        if (original.HasConfigurableSeverity)
        {
            await VerifyConfigurableSeverityAsync();
        }

        // Last, because a failed build deletes the program that has to run.
        await VerifyBuildAsync(original);
        if (original.ChecksOutput || points.Any(point => point.HasSameOutput))
        {
            originalOutput = await RunProgramAsync();
            VerifyOutput(original, originalOutput);
        }

        await VerifyNoFixAsync();
    }

    public async Task VerifyFixAsync(PackageTestPoint point, PackageFix fix)
    {
        var before = files.Read();
        await ApplyFixAsync(fix);
        VerifySources(point, before, files.Read());

        await VerifyBuildAsync(point);
        if (point.ChecksOutput)
        {
            VerifyOutput(point, await RunProgramAsync());
        }
    }

    private async Task VerifyConfigurableSeverityAsync()
    {
        var expected = original.LocateDiagnostics() ?? [];
        var rules = expected.Select(diagnostic => diagnostic.Id).ToImmutableHashSet();
        if (rules.IsEmpty)
        {
            throw new InvalidOperationException(
                "Declare the diagnostics whose severity is configurable.");
        }

        // An analyzer can report the same code with another rule when the first one is off.
        var enabledRules = rules.Union(definition.OnlyRules ?? []);
        files.WriteEditorConfig(options => options.WithSeverity(enabledRules, ReportDiagnostic.Suppress));
        await VerifyDiagnosticsAsync([], "with the rules turned off", WarningsAsErrors);

        files.WriteEditorConfig(options => options.WithSeverity(rules, ReportDiagnostic.Error));
        var errors = expected
            .Select(diagnostic => diagnostic with { Severity = DiagnosticSeverity.Error })
            .ToImmutableArray();
        await VerifyDiagnosticsAsync(errors, "with the rules as errors");

        files.WriteEditorConfig(options => options.WithSeverity(rules, ReportDiagnostic.Warn));
        var warnings = expected
            .Select(diagnostic => diagnostic with { Severity = DiagnosticSeverity.Warning })
            .ToImmutableArray();
        await VerifyDiagnosticsAsync(warnings, $"with the rules as warnings and {WarningsAsErrors}", WarningsAsErrors);

        files.WriteEditorConfig(static options => options);
    }

    private async Task VerifyBuildAsync(PackageTestPoint point)
    {
        var place = DescribePoint(point);
        if (point.LocateDiagnostics() is { } expected)
        {
            await VerifyDiagnosticsAsync(expected, place);
            return;
        }

        var errors = (await BuildAsync())
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToImmutableArray();
        ThrowIfDifferent([], errors, place);
    }

    private async Task VerifyDiagnosticsAsync(
        ImmutableArray<DiagnosticPattern> expected,
        string place,
        params string[] options)
    {
        ThrowIfDifferent(expected, await BuildAsync(options), place);
    }

    private void ThrowIfDifferent(
        ImmutableArray<DiagnosticPattern> expected,
        ImmutableArray<ReportedDiagnostic> reported,
        string place)
    {
        if (DiagnosticPattern.FindDifference(expected, reported) is { } difference)
        {
            throw Fail($"The build {place} reported other diagnostics.\n{difference}");
        }
    }

    private async Task<ImmutableArray<ReportedDiagnostic>> BuildAsync(params string[] options)
    {
        // Without a new log, the build failed before it got to the compiler.
        if (File.Exists(files.BuildLogPath))
        {
            File.Delete(files.BuildLogPath);
        }

        var build = await consumer.RunDotNetAsync(
            ["build", files.ProjectPath, "--no-incremental", .. options],
            expectedExitCode: null);
        if (!File.Exists(files.BuildLogPath))
        {
            throw new DotNetCommandFailedException("The build did not compile the consumer.", build);
        }

        var diagnostics = BuildLog.Read(files.BuildLogPath, files.ProjectDirectory);
        var failingSeverity = options.Contains(WarningsAsErrors)
            ? DiagnosticSeverity.Warning
            : DiagnosticSeverity.Error;
        var mustFail = diagnostics.Any(diagnostic => diagnostic.Severity >= failingSeverity);
        if (build.IsSuccess == mustFail)
        {
            var message = mustFail
                ? "The build must fail because of its diagnostics, but it succeeded."
                : "The build failed for another reason than the diagnostics of the consumer.";
            throw new DotNetCommandFailedException(message, build);
        }

        return diagnostics;
    }

    private async Task VerifyNoFixAsync()
    {
        if (original.UnfixableRules.IsEmpty)
        {
            return;
        }

        var before = files.Read();
        await FormatAsync(new PackageFix(original.UnfixableRules, FormatsWhitespace: false));
        var changed = FindChangedFiles(before, files.Read());
        if (changed.Length != 0)
        {
            throw Fail($"Expected no fix, but these files changed: {string.Join(", ", changed)}.");
        }
    }

    private async Task ApplyFixAsync(PackageFix fix)
    {
        var current = files.Read();
        for (var pass = 0; pass <= MaxFixPasses; pass++)
        {
            await FormatAsync(fix);
            var next = files.Read();
            if (FindChangedFiles(current, next).Length != 0)
            {
                current = next;
                continue;
            }

            if (pass == 0)
            {
                throw Fail($"No fix was applied for {string.Join(", ", fix.Rules)}.");
            }

            return;
        }

        throw Fail($"The fixes still change the sources after {MaxFixPasses} passes.");
    }

    private async Task FormatAsync(PackageFix fix)
    {
        // Given several rules at once, dotnet format applies them in a random order. By default it
        // also skips rules below a warning.
        foreach (var rule in fix.Rules)
        {
            await consumer.RunDotNetAsync(
                [
                    "format",
                    "analyzers",
                    files.ProjectPath,
                    "--no-restore",
                    "--severity",
                    "info",
                    "--diagnostics",
                    rule,
                ],
                environment: RepeatableOrder);
        }

        if (fix.FormatsWhitespace)
        {
            await consumer.RunDotNetAsync(["format", "whitespace", files.ProjectPath, "--no-restore"]);
        }
    }

    private void VerifySources(
        PackageTestPoint point,
        IReadOnlyDictionary<string, string> before,
        IReadOnlyDictionary<string, string> after)
    {
        foreach (var source in point.Sources)
        {
            var actual = after.GetValueOrDefault(source.FilePath);
            if (actual != source.Code.Text.ReplaceLineEndings("\n"))
            {
                throw Fail(
                    $"The fix left another text in '{source.FilePath}'.\n"
                    + $"Expected:\n{source.Code.Text}\nActual:\n{actual ?? "(no such file)"}");
            }
        }

        var undeclared = FindChangedFiles(before, after)
            .Except(point.Sources.Select(source => source.FilePath))
            .Select(path => $"{path}:\n{after.GetValueOrDefault(path, "(deleted)")}")
            .ToArray();
        if (undeclared.Length != 0)
        {
            throw Fail(
                "The fix changed files that are not declared with ExpectSource.\n"
                + string.Join("\n", undeclared));
        }
    }

    private static string[] FindChangedFiles(
        IReadOnlyDictionary<string, string> before,
        IReadOnlyDictionary<string, string> after)
    {
        return before
            .Except(after)
            .Concat(after.Except(before))
            .Select(file => file.Key)
            .Distinct()
            .ToArray();
    }

    /// <summary>Runs the program of the last build.</summary>
    private async Task<string> RunProgramAsync()
    {
        var run = await consumer.RunDotNetAsync(
            ["run", "--project", files.ProjectPath, "--no-build"]);
        return Normalize(run.StandardOutput);
    }

    private void VerifyOutput(PackageTestPoint point, string actual)
    {
        if (point.Output is { } output)
        {
            ThrowIfOtherOutput(Normalize(output), actual, DescribePoint(point));
        }

        if (point.HasSameOutput)
        {
            ThrowIfOtherOutput(originalOutput, actual, DescribePoint(point));
        }
    }

    private void ThrowIfOtherOutput(string expected, string actual, string place)
    {
        if (actual != expected)
        {
            throw Fail($"The program {place} printed something else.\nExpected:\n{expected}\nActual:\n{actual}");
        }
    }

    private static string Normalize(string output)
    {
        return output.ReplaceLineEndings("\n").TrimEnd();
    }

    private static string DescribePoint(PackageTestPoint point)
    {
        return point.Fix is { } fix
            ? $"after fixing {string.Join(", ", fix.Rules)}"
            : "of the original source";
    }

    private AnalyzerPackageTestException Fail(string problem)
    {
        return new AnalyzerPackageTestException($"{problem}\nThe consumer is in {consumer.Directory}.");
    }
}
