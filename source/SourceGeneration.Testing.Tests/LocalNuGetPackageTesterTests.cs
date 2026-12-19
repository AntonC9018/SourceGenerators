using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SourceGeneration.Testing.LocalNuGet;
using Xunit;

namespace SourceGeneration.Testing.Tests;

public sealed class LocalNuGetPackageTesterTests
{
    private const string ConsumerPath = "Consumer";

    [Fact]
    public async Task UsesExistingPackageInsteadOfPacking()
    {
        using var repository = TestRepository.Create();
        await repository.PackAsync();
        repository.SetPackageVersion("2.0.0");
        repository.WriteConsumer(ConsumerPath, "Console.WriteLine(Probe.Library.Name);");

        NuGetPackageFile? package = null;
        await AssertConsumerAsync(
            repository,
            consumer => consumer.Verify(async prepared =>
            {
                package = prepared.Packages[TestRepository.PackageId];
                var run = await prepared.RunDotNetAsync(["run"]);
                Assert.Contains("probe", run.StandardOutput);
            }));

        Assert.NotNull(package);
        Assert.Equal("1.0.0", package.Version);
    }

    [Fact]
    public async Task PacksProjectOncePerProcess()
    {
        using var repository = TestRepository.Create();
        repository.WriteConsumer(ConsumerPath, "");
        var tester = await LocalNuGetPackageTester.CreateAsync(
            repository.Root,
            new LocalNuGetPackageTesterOptions { PackageDirectory = null });
        var versions = new ConcurrentBag<string>();
        var test = CreateTest(consumer => consumer.Verify(prepared =>
            {
                versions.Add(prepared.Packages[TestRepository.PackageId].Version);
                return Task.CompletedTask;
            }))
            .Build();

        await Task.WhenAll(tester.AssertAsync(test), tester.AssertAsync(test));
        repository.SetPackageVersion("2.0.0");
        await tester.AssertAsync(test);

        Assert.Equal(["1.0.0", "1.0.0", "1.0.0"], versions);
    }

    [Fact]
    public async Task FailsWhenExistingPackageIsMissing()
    {
        using var repository = TestRepository.Create();
        Directory.CreateDirectory(
            Path.Combine(repository.Root, TestRepository.PackageDirectory));
        repository.WriteConsumer(ConsumerPath, "");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AssertConsumerAsync(repository));

        Assert.Contains("found none", exception.Message);
    }

    [Fact]
    public async Task FailsWhenSeveralExistingPackagesMatch()
    {
        using var repository = TestRepository.Create();
        await repository.PackAsync();
        repository.SetPackageVersion("2.0.0");
        await repository.PackAsync();
        repository.WriteConsumer(ConsumerPath, "");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AssertConsumerAsync(repository));

        Assert.Contains(
            "found Probe.Library.1.0.0.nupkg, Probe.Library.2.0.0.nupkg",
            exception.Message);
    }

    [Fact]
    public async Task ReadsPackageMetadataAndContent()
    {
        using var repository = TestRepository.Create();
        await repository.PackAsync();

        var package = await NuGetPackageFile.ReadAsync(
            Directory
                .EnumerateFiles(Path.Combine(repository.Root, TestRepository.PackageDirectory))
                .Single());

        Assert.Equal(TestRepository.PackageId, package.Id);
        Assert.Equal("MIT", package.LicenseExpression);
        Assert.Equal("README.md", package.Readme);
        Assert.Empty(package.Dependencies);
        Assert.Contains("lib/net11.0/Library.dll", package.Entries);
        Assert.Equal("# Probe"u8.ToArray(), package.ReadEntry("README.md"));
        Assert.Throws<FileNotFoundException>(() => package.ReadEntry("missing"));
    }

    [Fact]
    public async Task ChecksExitCodeUnlessAnyIsAccepted()
    {
        using var repository = TestRepository.Create();
        await repository.PackAsync();
        repository.WriteConsumer(ConsumerPath, "Missing();");

        await AssertConsumerAsync(
            repository,
            consumer => consumer.Verify(async prepared =>
            {
                await prepared.RunDotNetAsync(["build"], expectedExitCode: 1);
                var build = await prepared.RunDotNetAsync(["build"], expectedExitCode: null);
                Assert.Equal(1, build.ExitCode);
                await Assert.ThrowsAsync<DotNetCommandFailedException>(
                    () => prepared.RunDotNetAsync(["build"]));
            }));
    }

    [Fact]
    public async Task PreparesEmptyConsumer()
    {
        using var repository = TestRepository.Create();
        await repository.PackAsync();

        IEnumerable<string?> files = [];
        var test = new PackageConsumptionTestBuilder(nameof(PreparesEmptyConsumer))
            .AddPackage(TestRepository.ProjectPath)
            .AddEmptyConsumer(
                "Empty",
                prepared =>
                {
                    files = Directory
                        .EnumerateFiles(prepared.Directory)
                        .Select(Path.GetFileName)
                        .ToArray();
                    return Task.CompletedTask;
                })
            .Build();
        var tester = await CreateTesterAsync(repository);
        await tester.AssertAsync(test);

        Assert.Equal(["NuGet.Config"], files);
    }

    [Fact]
    public async Task IsolatesConsumerEnvironment()
    {
        using var repository = TestRepository.Create();
        await repository.PackAsync();
        repository.WriteConsumer(
            ConsumerPath,
            """
            using System.ComponentModel;
            using System.Diagnostics;

            Console.WriteLine("variable: " + Environment.GetEnvironmentVariable("PROBE"));
            try
            {
                using var process = Process.Start("git", "--version");
                process.WaitForExit();
                Console.WriteLine("blocked: " + (process.ExitCode == 99));
            }
            catch (Win32Exception)
            {
                Console.WriteLine("blocked: True");
            }
            """);

        await AssertConsumerAsync(
            repository,
            consumer => consumer
                .BlockCommands("git")
                .Verify(async prepared =>
                {
                    var run = await prepared.RunDotNetAsync(
                        ["run"],
                        environment: new Dictionary<string, string?> { ["PROBE"] = "value" });
                    Assert.Contains("variable: value", run.StandardOutput);
                    Assert.Contains("blocked: True", run.StandardOutput);
                }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoresOtherPackagesOnlyWhenNuGetOrgIsAllowed(bool isAllowed)
    {
        using var repository = TestRepository.Create();
        await repository.PackAsync();
        repository.WriteConsumer(
            ConsumerPath,
            "Console.WriteLine(Probe.Library.Name);",
            packageReferences: """<PackageReference Include="xunit.abstractions" Version="2.0.3" />""");
        var builder = CreateTest(
            consumer => consumer.Verify(prepared =>
                prepared.RunDotNetAsync(["build"], expectedExitCode: isAllowed ? 0 : 1)));
        if (isAllowed)
        {
            builder.AllowNuGetOrg();
        }

        var tester = await CreateTesterAsync(repository);
        await tester.AssertAsync(builder.Build());
    }

    [Fact]
    public void RejectsVerifyTogetherWithDefaultSteps()
    {
        Assert.Throws<InvalidOperationException>(
            () => CreateTest(consumer => consumer
                .ExpectRun()
                .Verify(static _ => Task.CompletedTask)));
    }

    private static async Task AssertConsumerAsync(
        TestRepository repository,
        Action<ConsumerFixtureBuilder>? configure = null)
    {
        var tester = await CreateTesterAsync(repository);
        await tester.AssertAsync(CreateTest(configure).Build());
    }

    private static PackageConsumptionTestBuilder CreateTest(
        Action<ConsumerFixtureBuilder>? configure)
    {
        return new PackageConsumptionTestBuilder(nameof(LocalNuGetPackageTesterTests))
            .AddPackage(TestRepository.ProjectPath)
            .AddProjectConsumer(ConsumerPath, configure);
    }

    private static ValueTask<LocalNuGetPackageTester> CreateTesterAsync(TestRepository repository)
    {
        return LocalNuGetPackageTester.CreateAsync(
            repository.Root,
            new LocalNuGetPackageTesterOptions
            {
                PackageDirectory = TestRepository.PackageDirectory,
            });
    }
}
