using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using SourceGeneration.Testing.LocalNuGet;

namespace SourceGeneration.Testing;

/// <summary>A consumer, and what to expect of the original and after each fix.</summary>
internal sealed record AnalyzerPackageTest(
    PackageTestDefinition Definition,
    ImmutableArray<PackageTestPoint> Points)
{
    public async Task RunAsync()
    {
        var tester = Definition.Tester
            ?? await LocalNuGetPackageTester.CreateAsync(callerFilePath: Definition.CallerFilePath);
        var builder = new PackageConsumptionTestBuilder(Definition.Name)
            .AddPackage(Definition.PackageProject)
            .AddEmptyConsumer(ConsumerFiles.ProjectName, VerifyAsync);
        if (Definition.AllowsNuGetOrg)
        {
            builder.AllowNuGetOrg();
        }

        await tester.AssertAsync(builder.Build());
    }

    private async Task VerifyAsync(PackageConsumer consumer)
    {
        var run = new AnalyzerPackageTestRun(
            Definition,
            consumer,
            new ConsumerFiles(Definition, consumer),
            Points);
        await run.VerifyOriginalAsync();
        foreach (var point in Points.Skip(1))
        {
            await run.VerifyFixAsync(point, point.Fix!);
        }
    }
}
