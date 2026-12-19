# Anton.SourceGeneration.AnalyzerPackageTesting

Tests a packed analyzer in a real project: dotnet restores the package, builds the project and
applies the fixes. Sources, spans and rules are written as in
[RoslynTesting](https://github.com/AntonC9018/SourceGenerators/blob/master/source/SourceGeneration.RoslynTesting/README.md).

```csharp
var value = TestSpan.Create("value");

await AnalyzerPackageTestBuilder
    .For("Package/MyRules.Package.csproj")
    .WithSource($$"""
        System.Console.WriteLine(C.Get());
        static class C { public static int Get() { var {{value}} = 1; return value; } }
        """)
    .WithOnlyRules(MyAnalyzer.Rule)
    .ExpectDiagnostic(MyAnalyzer.Rule, value)
    .ExpectConfigurableSeverity()
    .Fix(MyAnalyzer.Rule)
    .ExpectSource(fixedSource)
    .ExpectNoDiagnostics()
    .ExpectSameOutput()
    .RunAsync();
```

## Diagnostics

- The declared diagnostics must match all warnings and errors of the build, including those of the
  compiler. They come from the log the compiler writes, not from the console.
- `WithOnlyRules` makes these rules warnings and turns off all others. Without it, the rules have the
  severity that the package gives them.
- `ExpectConfigurableSeverity` also builds with the declared rules turned off, as errors, and as
  warnings with `-warnaserror`.
- `ExpectNoFix` checks that `dotnet format` changes nothing.

## Fixes

- `Fix` runs `dotnet format analyzers` for one rule after another, in the given order, until it
  changes nothing.
- Declare every file that changes with `ExpectSource`. It compares the whole text.
- Spans in the expected source locate the diagnostics that are left.
- `WithWhitespaceFormatting` also runs `dotnet format whitespace`.

## Project

- `InProject` sets the target framework, language version and nullable context.
- `AllowNuGetOrg` is needed when the package has dependencies.
- `WithBuildProperty`, `WithSeverity` and `WithOption` configure the project and its `.editorconfig`.
- `WithEditorConfigFromPackage` starts the `.editorconfig` with a file of the package.
- `WithAdditionalProject` adds a project that the consumer references.
- `ExpectOutput` and `ExpectSameOutput` run the consumer, so its sources need an entry point.

The package comes from `LocalNuGetPackageTester`, so `PACKAGE_TESTING_DIRECTORY`
[selects packages that are already built](https://github.com/AntonC9018/SourceGenerators/blob/master/source/SourceGeneration.PackageTesting/README.md#testing-packages-that-are-already-built).
The temporary consumer is kept when a test fails.
