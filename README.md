# Source Generators

C# source generators and tooling for building them, originally written at Flowqe
([original repository](https://dev.azure.com/flowqe-inc/Flowqe.Public/_git/Flowqe.SourceGenerators)).
Licensed under MIT.

## Contents

- **Generators** (`source/SourceGenerators`): `AutoConstructor`, `AutoImplementedProperties`,
  `EntityOwnership` ([README](source/SourceGenerators/EntityOwnership/README.md)),
  `PropertyCacheHelper`.
- **`Anton.SourceGeneration.Sdk`**: an MSBuild Project SDK for generators, analyzers,
  code fixes, their tests, and analyzer packages.
- **`Anton.SourceGeneration`**: helper library for writing generators.
- **`Anton.SourceGeneration.RoslynTesting`**: test builders with named spans and fix chains
  ([README](source/SourceGeneration.RoslynTesting/README.md)).
  SDK 1.1.1 and RoslynTesting 1.0.1 or later pin patched testing dependencies;
  see [testing dependencies](docs/testing-dependencies.md) for upgrading from 1.1.0.
- **`Anton.SourceGeneration.PackageTesting`**: `LocalNuGetPackageTester` packs a project,
  restores it in a fresh consumer, and runs builds or steps of your own
  ([README](source/SourceGeneration.PackageTesting/README.md)).
- **`Anton.SourceGeneration.AnalyzerPackageTesting`**: checks the diagnostics and fixes of a packed
  analyzer in a real project ([README](source/SourceGeneration.AnalyzerPackageTesting/README.md)).

## Project SDK

Declare the SDK with a version in each project:

```xml
<Project Sdk="Anton.SourceGeneration.Sdk/1.2.0" />
```

The project file name selects its role. For a product named `MyRules`:

```text
MyRules/
  Shared/MyRules.Shared.csproj                 (Microsoft.NET.Sdk, netstandard2.0)
  SourceGenerator/MyRules.SourceGenerator.csproj
  Analyzers/MyRules.Analyzers.csproj
  CodeFixes/MyRules.CodeFixes.csproj
  Package/MyRules.Package.csproj
  SourceGeneratorTests/MyRules.SourceGenerator.Tests.csproj
  AnalyzerTests/MyRules.Analyzers.Tests.csproj
  CodeFixTests/MyRules.CodeFixes.Tests.csproj
```

Every SDK project references the sibling `Shared` project, and the SDK injects
the Roslyn, helper, and test packages each role needs (listed below). Additional references:

| Project suffix | Sibling references | Result |
| --- | --- | --- |
| `.SourceGenerator` | — | Packs a source generator |
| `.Analyzers` | — | Analyzer for the package project |
| `.CodeFixes` | `.Analyzers` | Code fix for the package project |
| `.Package` | `.Analyzers`, `.CodeFixes` | Packs both into one NuGet package |
| `.SourceGenerator.Tests` | `.SourceGenerator` | Tests a generator |
| `.Analyzers.Tests` | `.Analyzers` | Tests an analyzer |
| `.CodeFixes.Tests` | `.Analyzers`, `.CodeFixes` | Tests a code fix |
| `.Tests` | — | Tests shared code or helpers |

Conventions:

- Roslyn projects target `netstandard2.0`; test projects target `net10.0`.
  Override with `TargetFramework`.
- Assemblies are packed under `analyzers/dotnet/cs`, including shared and helper assemblies.
  The shared assembly and `Anton.Utils.Shared` also go under `lib/netstandard2.0`.
- Set `PackageId` and `Version` in the `.Package` project if its package name differs
  from the project name.
- Analyzers that declare diagnostics need `AnalyzerReleases.Unshipped.md`.
- Analyzer and code-fix test projects get a static using for `InterpolateDiagnostic`.

### Packing into a regular library

A library that uses `Microsoft.NET.Sdk` can ship generators, analyzers and code fixes in its own
package. Mark the references, and import `PackAnalyzers.targets` after them:

```xml
<ItemGroup>
  <ProjectReference Include="../MyRules/Analyzers/MyRules.Analyzers.csproj" PackAsAnalyzer="true" />
</ItemGroup>
<Import Project="PackAnalyzers.targets" Sdk="Anton.SourceGeneration.Sdk" Version="1.2.0" />
```

The library is also compiled with them. The package gets them and their shared and helper
assemblies under `analyzers/dotnet/cs`, and nothing extra under `lib`.
The referenced projects must use this SDK, version 1.2.0 or later.

### Managing package references yourself

Since 1.1.0, set `AntonSourceGenerationInjectPackages` to `false` (in the project,
`Directory.Build.props`, or on the command line, but not `Directory.Build.targets`)
to suppress every SDK-injected package and the `InterpolateDiagnostic` static using.
The `Anton*Version` properties then no longer pick versions. Roles, references, target frameworks,
and packing conventions (including `SuppressDependenciesWhenPacking` on `.Package`)
still apply. You then supply:

| Project suffix | Packages |
| --- | --- |
| `.SourceGenerator`, `.Analyzers`, `.CodeFixes`, `.Package` | PolySharp; Microsoft.CodeAnalysis.Analyzers; Microsoft.CodeAnalysis.CSharp; Anton.SourceGeneration; Anton.Utils.Shared |
| `.CodeFixes` (additional) | Microsoft.CodeAnalysis.CSharp.Workspaces; System.Composition.AttributedModel |
| `.Tests` | Anton.SourceGeneration; Anton.Utils.Shared; Microsoft.NET.Test.Sdk; xunit; xunit.runner.visualstudio; coverlet.collector; Microsoft.CodeAnalysis.CSharp; Microsoft.CodeAnalysis.CSharp.Workspaces |
| `.SourceGenerator.Tests` (additional) | Microsoft.CodeAnalysis.CSharp.SourceGenerators.Testing; System.Security.Cryptography.Pkcs |
| `.Analyzers.Tests` (additional) | Microsoft.CodeAnalysis.CSharp.Analyzer.Testing; Anton.SourceGeneration.RoslynTesting; System.Security.Cryptography.Pkcs |
| `.CodeFixes.Tests` (additional) | Microsoft.CodeAnalysis.CSharp.CodeFix.Testing; Anton.SourceGeneration.RoslynTesting; System.Security.Cryptography.Pkcs |

Opted-out `.SourceGenerator` projects must set their own `PrivateAssets="all"`
and supply helper assemblies themselves. Without PolySharp, provide your own polyfills.

## Development

- Open `SourceGenerators.slnx` for everything, or a solution under
  `source/SourceGenerators/<generator>` for one generator.
  Regenerate solutions with `./build/generate-solutions.sh`.
- Tests in this repository target `net11.0` (see `source/Directory.Build.props`).
- `./build/test-sdk-consumer.sh` packs the SDK into a local feed and builds and tests
  an external consumer across all roles and a direct RoslynTesting consumer,
  with normal audit settings.
- Pushes to `master` publish packages to NuGet.org.
- Run `dotnet build-server shutdown` to refresh cached source generators.

Polyfills and MSBuild configuration are largely borrowed from
[ComputeSharp](https://github.com/Sergio0694/ComputeSharp) (thanks, Sergio!).
