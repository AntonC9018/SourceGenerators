# Anton.SourceGeneration.RoslynTesting

This library provides builders for Roslyn analyzer and code fix tests.
The SourceGeneration SDK references it automatically from projects ending in
`.Analyzers.Tests` or `.CodeFixes.Tests`, and supplies a static using for
`InterpolateDiagnostic`.

Versions since 1.0.1 require `System.Security.Cryptography.Pkcs` 9.0.21 transitively
to repair the dependency inherited from Roslyn Testing 1.1.4. Direct package
consumers receive this dependency too; no advisory suppression is required.
See [compatible versions and adoption](https://github.com/AntonC9018/SourceGenerators/blob/master/docs/testing-dependencies.md).

## Spans and expectations

A test names the code it talks about with `TestSpan` and puts it in the source once.

```csharp
var call = TestSpan.Create("Check()");
await AnalyzerTestBuilder
    .For<MyAnalyzer, DefaultVerifier>()
    .WithSource($$"""
        class C
        {
            bool Check() => true;
            bool M() => {{call}};
        }
        """)
    .ExpectDiagnostic(MyAnalyzer.Rule, call)
    .RunAsync();
```

Analyzer tests compare all reported diagnostics with the declared ones and require the
source to compile, unless `AllowCompilerErrors()` is set. Without a span,
`ExpectDiagnostic(rule)` accepts any location.

## Fix chains

`Fix` copies the test, so one test can start several chains. Every expectation applies to
the source at its place in the chain, and nothing is checked that isn't declared.

```csharp
var test = CodeFixTestBuilder
    .For<MyAnalyzer, MyCodeFixProvider, DefaultVerifier>()
    .WithSource(source)
    .ExpectDiagnostic(MyAnalyzer.Rule, first)
    .ExpectDiagnostic(MyAnalyzer.Rule, second);

await test
    .Fix(MyAnalyzer.Rule).On(first)
    .ExpectDiagnostic(MyAnalyzer.Rule, second)
    .Fix(MyAnalyzer.Rule).On(second)
    .ExpectNoDiagnostics()
    .ExpectCompiles()
    .RunAsync();
```

- Select findings with `On(spans)`, `OnSingle()`, `OnEach()` (until none is left) or
  `OnAll(FixAllScope)`. Pass the equivalence key to `Fix` if a rule offers several fixes.
- A span follows its code through a fix: an edit before it moves it, one inside it resizes
  it. It is lost if the fix replaces it or crosses its edge.
- `ExpectFixes` lists the offered keys in order, and `ExpectNoFix` rules one out.
- `ExpectOutput` runs `C.Run()` in memory; `ExpectSameOutput` compares it with the original.
- `WithFixedCode` pins the whole fixed source.
- `RunAsync` returns a `TestOutcome` with the final text, document and diagnostics.

`RoslynTestProject` describes the tested project: language version, nullable context,
references and compilation options. Pass it to `InProject`.

## Configuration options

Configure `.editorconfig` and `.globalconfig` directly on the builder without hand-writing headers
or repeating rule IDs:

- `WithSeverity(ReportDiagnostic)` sets the severity of every rule on the primary analyzer;
  `WithSeverity(DiagnosticDescriptor, ReportDiagnostic)` and `WithSeverity(string, ReportDiagnostic)`
  target a specific rule or diagnostic ID.
- `WithOption(key, value)` sets an `[*.cs]` `.editorconfig` option, and
  `WithOption(DiagnosticDescriptor, name, value)` emits `dotnet_code_quality.<id>.<name>`.
- `WithBuildProperty(name, value)` emits `build_property.<name>` in `.globalconfig`.
- Chained calls merge cleanly with `WithEditorConfig` and `WithGlobalConfig`.

## Interpolated diagnostics

`TestCode.Create` with `InterpolateDiagnostic` declares a diagnostic inside the source.
A locationless `DiagnosticExpectation` also checks its severity:

```csharp
TestCode.Create($"class {InterpolateDiagnostic(
    "C",
    new DiagnosticExpectation("RULE001", DiagnosticSeverity.Warning))} {{ }}");
```

`ExpectDiagnostic(DiagnosticResult)` passes a separate Roslyn expectation through. It does
not modify a diagnostic already declared by an interpolation marker.

## Other test libraries

`TestCode.Parse` returns the source without markup, and the positions of its spans and marked
diagnostics. `EditorConfigOptions` formats severities and options for an `.editorconfig`.
