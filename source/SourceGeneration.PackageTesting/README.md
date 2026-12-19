# Anton.SourceGeneration.PackageTesting

This test library checks a NuGet package in a temporary consumer project.
`LocalNuGetPackageTester` packs the projects added through
`PackageConsumptionTestBuilder`, creates a local feed and fresh NuGet cache,
copies each consumer fixture, and
replaces fixture package versions with the versions it just packed.

For an analyzer with a code fix, configure a project consumer:

```csharp
var tester = await LocalNuGetPackageTester.CreateAsync();
const string diagnosticId = "RULE001";
var test = new PackageConsumptionTestBuilder(nameof(PackagedCodeFixWorks))
    .AddPackage("Package/MyRules.Package.csproj")
    .AddProjectConsumer(
        "Tests/Consumers/ReturnDecision",
        consumer => consumer.ExpectCodeFix(
            diagnosticId: diagnosticId,
            sourcePath: "Consumer.cs",
            expectedSourcePath: "Tests/Expected/ReturnDecision.Fixed.cs.txt"))
    .Build();

await tester.AssertAsync(test);
```

The consumer source path is relative to the copied consumer directory, and the
expected source path is relative to the repository root. The helper checks that
the diagnostic makes the first build fail, runs `dotnet format analyzers` for
that diagnostic, compares the fixed source, and then checks that the consumer
builds. It uses the repository's `global.json` in the temporary consumer when
one exists. `AddSingleFileConsumer` and `AddProjectConsumer` can also configure
expected exit codes and output through `ExpectRun`.

## Steps of your own

`Verify` replaces the default build. It gets the prepared consumer, which can run any dotnet
command:

```csharp
consumer => consumer
    .BlockCommands("npm", "npx")
    .Verify(prepared => prepared.RunDotNetAsync(["run", "--", "argument"]))
```

- `RunDotNetAsync` throws if the exit code is not the expected one. It can also set or remove
  environment variables.
- `BlockCommands` proves that the package works without a program. On Linux and macOS the program
  exits with code 99. On Windows every directory that contains it is left out of `PATH`.
- `Packages` has the metadata and files of each tested package. `NuGetPackageFile.ReadAsync` reads
  the same from any `.nupkg`.

`AddEmptyConsumer` is for a consumer without a fixture: its steps write the project themselves.

To check what an analyzer reports and fixes, use
[AnalyzerPackageTesting](https://github.com/AntonC9018/SourceGenerators/blob/master/source/SourceGeneration.AnalyzerPackageTesting/README.md).

## Other packages

A consumer can only restore the tested packages. `AllowNuGetOrg()` on the test builder also allows
nuget.org, but never for the tested package ids.

## Testing packages that are already built

Set `PACKAGE_TESTING_DIRECTORY` (or `LocalNuGetPackageTesterOptions.PackageDirectory`) to a
directory of `.nupkg` files, and the tests use those files instead of packing. This lets a release
workflow run the same tests on the exact files it publishes:

```yaml
- run: dotnet pack --configuration Release --output artifacts
- run: dotnet test
  env:
    PACKAGE_TESTING_DIRECTORY: artifacts
```

A relative path starts at the repository root. A test fails if the directory does not have exactly
one package with the id of each project passed to `AddPackage`.

## Speed

Each project is packed once per test process, so test classes can run in parallel.

## Scope

The library targets `net10.0`. It contains the package-test setup only; the
generator snapshot helpers remain in the `SourceGeneration.Testing` project.
