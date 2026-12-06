using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.Testing.Model;
using Microsoft.CodeAnalysis.Text;

namespace SourceGeneration.Testing;

/// <summary>
/// Runs a test through Roslyn testing, which creates the projects and matches the diagnostics.
/// </summary>
internal sealed class RoslynTest<TVerifier>
    : CSharpCodeFixTest<EmptyDiagnosticAnalyzer, EmptyCodeFixProvider, TVerifier>
    where TVerifier : IVerifier, new()
{
    /// <summary>Stops <see cref="FixTarget.Each"/> when a fix doesn't remove its finding.</summary>
    private const int MaxRepeatedFixes = 50;

    private const string AnalyzerCrashId = "AD0001";

    private readonly TestDefinition definition;
    private readonly ImmutableArray<TestPoint> points;
    private readonly TrackedSpans spans = new();
    private EvaluatedProjectState? evaluated;
    private ImmutableArray<EvaluatedProjectState> additionalProjects = [];
    private TestOutcome? outcome;
    private string? originalOutput;

    private RoslynTest(TestDefinition definition, TestPoint original, ImmutableArray<TestPoint> points)
    {
        this.definition = definition;
        this.points = points;

        var source = definition.Source
            ?? throw new InvalidOperationException("Configure source code before running the test.");
        AddSource(source);
        foreach (var additional in definition.AdditionalSources)
        {
            AddSource(additional);
        }

        foreach (var config in definition.ConfigFiles)
        {
            TestState.AnalyzerConfigFiles.Add((config.Path!, config.Code.Source));
        }

        if (definition.Project is { } project)
        {
            // The project supplies all references, so this moniker never gets resolved.
            ReferenceAssemblies = new ReferenceAssemblies("net10.0");
            TestState.AdditionalReferences.AddRange(project.References);
            TestState.OutputKind = project.Options.OutputKind;
            // Like a build without a documentation file.
            TestState.DocumentationMode = DocumentationMode.Parse;
        }

        foreach (var additional in definition.AdditionalProjects)
        {
            AddProject(additional);
        }

        if (definition.AllowsCompilerErrors)
        {
            CompilerDiagnostics = CompilerDiagnostics.None;
        }

        foreach (var expected in original.Diagnostics ?? [])
        {
            AddOriginalDiagnostic(expected);
        }
    }

    private TestOutcome Outcome => outcome
        ?? throw new InvalidOperationException("The test has not run.");

    /// <summary>The current sources, which change with every fix.</summary>
    private EvaluatedProjectState Current
    {
        get => evaluated ?? throw new InvalidOperationException("The test has not evaluated its sources.");
        set => evaluated = value;
    }

    /// <summary>Creates a test which checks the original source and then every fix.</summary>
    public static RoslynTest<TVerifier> Create(TestDefinition definition, ImmutableArray<TestPoint> points)
    {
        return new RoslynTest<TVerifier>(definition, points[0], points);
    }

    /// <summary>Creates a regular Roslyn testing code fix test.</summary>
    public static RoslynTest<TVerifier> CreatePinned(
        TestDefinition definition,
        TestPoint original,
        string fixedCode,
        string? equivalenceKey)
    {
        var needsChain = original.Compiles
            || original.Output is not null
            || !original.OfferedFixes.IsEmpty
            || !original.UnavailableFixes.IsEmpty
            || original.Diagnostics?.Any(expected => expected is ExpectedDiagnostic.Anywhere) == true;
        if (needsChain)
        {
            throw new InvalidOperationException(
                "Fixed code can only be combined with diagnostics at known locations.");
        }

        return new RoslynTest<TVerifier>(definition, original, points: [])
        {
            FixedCode = fixedCode,
            CodeActionEquivalenceKey = equivalenceKey,
        };
    }

    public async Task<TestOutcome> RunToOutcomeAsync()
    {
        await RunAsync();
        return Outcome;
    }

    protected override IEnumerable<DiagnosticAnalyzer> GetDiagnosticAnalyzers()
    {
        return definition.Analyzers;
    }

    protected override IEnumerable<CodeFixProvider> GetCodeFixProviders()
    {
        return definition.CodeFixes;
    }

    protected override ParseOptions CreateParseOptions()
    {
        var options = (CSharpParseOptions)base.CreateParseOptions();
        return definition.Project is { } project
            ? options.WithLanguageVersion(project.LanguageVersion)
            : options;
    }

    protected override CompilationOptions CreateCompilationOptions()
    {
        return definition.Project?.Options ?? base.CreateCompilationOptions();
    }

    protected override Project ApplyCompilationOptions(Project project)
    {
        // Roslyn testing lists every supported rule as Default, which masks a configured "error".
        var applied = base.ApplyCompilationOptions(project);
        var options = applied.CompilationOptions!;
        var rules = options.SpecificDiagnosticOptions
            .Where(rule => rule.Value != ReportDiagnostic.Default)
            .ToImmutableDictionary();
        var configured = applied.WithCompilationOptions(options.WithSpecificDiagnosticOptions(rules));
        return configured.Solution.ProjectIds
            .Where(id => id != configured.Id)
            .Aggregate(configured.Solution, (solution, id) => solution
                .WithProjectParseOptions(id, configured.ParseOptions!)
                .WithProjectCompilationOptions(id, configured.CompilationOptions!))
            .GetProject(configured.Id)!;
    }

    protected override async Task RunImplAsync(CancellationToken cancellationToken)
    {
        if (points.IsEmpty)
        {
            await base.RunImplAsync(cancellationToken);
            EvaluateOriginalSource();
            var fixedSources = FixedState.Sources.Concat(Current.Sources.Skip(FixedState.Sources.Count));
            Current = Current.WithSources(fixedSources.Select(WithoutMarkup).ToImmutableArray());
            outcome = await CreateOutcomeAsync(cancellationToken);
            return;
        }

        var markedDiagnostics = EvaluateOriginalSource();
        await CheckOriginalAsync(markedDiagnostics, cancellationToken);

        // From here on, only declared expectations are checked.
        CompilerDiagnostics = CompilerDiagnostics.None;
        TestBehaviors |= TestBehaviors.SkipGeneratedCodeCheck | TestBehaviors.SkipSuppressionCheck;
        for (var index = 1; index < points.Length; index++)
        {
            var verifier = Verify.PushContext($"Fix {index} ({points[index].Fix!.DiagnosticId})");
            await ApplyAsync(points[index].Fix!, verifier, cancellationToken);
            await CheckFixedAsync(points[index], verifier, cancellationToken);
        }

        outcome = await CreateOutcomeAsync(cancellationToken);
    }

    private void AddSource(TestSource source)
    {
        var path = source.Path ?? DefaultFilePath;
        TestState.Sources.Add((path, source.Code.Source));
        ExpectedDiagnostics.AddRange(source.Code.ExpectedDiagnostics);

        // Roslyn testing checks suppression by disabling the rules at the top of the file, which
        // doesn't work for source that restores them.
        if (source.Code.Source.Contains("#pragma warning restore", StringComparison.Ordinal))
        {
            TestBehaviors |= TestBehaviors.SkipSuppressionCheck;
        }
    }

    private void AddProject(TestSource source)
    {
        var baseName = Path.GetFileNameWithoutExtension(source.Path!);
        var name = baseName;
        var suffix = 2;
        while (name == TestState.Name || TestState.AdditionalProjects.ContainsKey(name))
        {
            name = $"{baseName}_{suffix++}";
        }

        var project = TestState.AdditionalProjects[name];
        project.Sources.Add((source.Path!, source.Code.Source));
        project.AdditionalReferences.AddRange(TestState.AdditionalReferences);
        ExpectedDiagnostics.AddRange(source.Code.ExpectedDiagnostics);
        if (TestState.Sources.Any(existing => existing.filename == source.Path))
        {
            // Roslyn testing's suppression and generated-code checks match files by path only.
            TestBehaviors |= TestBehaviors.SkipSuppressionCheck | TestBehaviors.SkipGeneratedCodeCheck;
        }
    }

    private void AddOriginalDiagnostic(ExpectedDiagnostic expected)
    {
        switch (expected)
        {
            case ExpectedDiagnostic.AtSpan(var result, var span):
                // Roslyn testing locates the span through its markup.
                ExpectedDiagnostics.Add(result.WithLocation(span.Marker));
                break;
            case ExpectedDiagnostic.Exact(var result):
                ExpectedDiagnostics.Add(result);
                break;
        }
    }

    /// <summary>Removes the markup from the sources and returns the diagnostics it declares.</summary>
    private ImmutableArray<DiagnosticResult> EvaluateOriginalSource()
    {
        foreach (var (path, content) in TestState.Sources)
        {
            spans.Add(TestState.Name, path, content.ToString());
        }

        foreach (var (projectName, additionalProject) in TestState.AdditionalProjects)
        {
            foreach (var (path, content) in additionalProject.Sources)
            {
                spans.Add(projectName, path, content.ToString());
            }
        }

        var analyzers = definition.Analyzers.ToArray();
        var rules = analyzers.SelectMany(analyzer => analyzer.SupportedDiagnostics).ToImmutableArray();
        var state = TestState
            .WithInheritedValuesApplied(baseState: null, fixableDiagnostics: [])
            .WithProcessedMarkup(MarkupOptions, GetDefaultDiagnostic(analyzers), rules, [], DefaultFilePath);
        Current = new EvaluatedProjectState(state, ReferenceAssemblies);
        additionalProjects = state.AdditionalProjects.Values
            .Select(project => new EvaluatedProjectState(project, ReferenceAssemblies))
            .ToImmutableArray();
        return state.ExpectedDiagnostics.ToImmutableArray();
    }

    private async Task CheckOriginalAsync(
        ImmutableArray<DiagnosticResult> markedDiagnostics,
        CancellationToken cancellationToken)
    {
        var original = points[0];
        var verifier = Verify.PushContext("Original source");
        if (original.Diagnostics is not null || !markedDiagnostics.IsEmpty)
        {
            var unlocated = original.Diagnostics?.OfType<ExpectedDiagnostic.Anywhere>() ?? [];
            await CheckDiagnosticsAsync(markedDiagnostics, unlocated, verifier, cancellationToken);
        }

        await CheckFixesAndCompilationAsync(original, verifier, cancellationToken);
        if (points.Any(point => point.HasSameOutput))
        {
            originalOutput = await RunProgramAsync(verifier, cancellationToken);
        }
    }

    private async Task CheckFixedAsync(TestPoint point, IVerifier verifier, CancellationToken cancellationToken)
    {
        if (point.Diagnostics is { } diagnostics)
        {
            var located = new List<DiagnosticResult>();
            foreach (var expected in diagnostics)
            {
                switch (expected)
                {
                    case ExpectedDiagnostic.AtSpan(var result, var span):
                        located.Add(At(result, FindSpan(span, verifier)));
                        break;
                    case ExpectedDiagnostic.Exact(var result):
                        located.Add(result.WithDefaultPath(DefaultFilePath));
                        break;
                }
            }

            var unlocated = diagnostics.OfType<ExpectedDiagnostic.Anywhere>();
            await CheckDiagnosticsAsync(located, unlocated, verifier, cancellationToken);
        }

        await CheckFixesAndCompilationAsync(point, verifier, cancellationToken);
        if (point.HasSameOutput)
        {
            verifier.Equal(
                originalOutput,
                await RunProgramAsync(verifier, cancellationToken),
                "The fix changes the output of the program.");
        }
    }

    private async Task CheckDiagnosticsAsync(
        IReadOnlyCollection<DiagnosticResult> located,
        IEnumerable<ExpectedDiagnostic.Anywhere> unlocated,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var expected = located.ToList();
        var ids = unlocated.ToArray();
        if (ids.Length != 0)
        {
            var project = await CreateProjectAsync(Current, additionalProjects, cancellationToken);
            var reported = await GetSolutionDiagnosticsAsync(project.Solution, verifier, cancellationToken);
            expected.AddRange(Locate(ids, located, reported));
        }

        await VerifyDiagnosticsAsync(Current, additionalProjects, expected.ToArray(), verifier, cancellationToken);
    }

    /// <summary>
    /// Gives each expectation the location of a reported diagnostic. Roslyn testing then fails for
    /// those that have none.
    /// </summary>
    private static IEnumerable<DiagnosticResult> Locate(
        IEnumerable<ExpectedDiagnostic.Anywhere> expectations,
        IReadOnlyCollection<DiagnosticResult> located,
        IEnumerable<Diagnostic> reported)
    {
        var available = reported.ToList();
        foreach (var result in located)
        {
            var index = available.FindIndex(diagnostic => Describes(result, diagnostic));
            if (index >= 0)
            {
                available.RemoveAt(index);
            }
        }

        var ordered = expectations
            .OrderBy(expectation => ChecksSeverity(expectation.Result) ? 0 : 1);
        foreach (var expectation in ordered)
        {
            var match = available.Find(diagnostic =>
                diagnostic.Id == expectation.Result.Id
                && (!ChecksSeverity(expectation.Result) || diagnostic.Severity == expectation.Result.Severity));
            if (match is null || !match.Location.IsInSource)
            {
                yield return expectation.Result;
                continue;
            }

            available.Remove(match);
            yield return At(expectation.Result, match.Location.GetLineSpan());
        }
    }

    private static bool ChecksSeverity(DiagnosticResult result)
    {
        return !result.Options.HasFlag(DiagnosticOptions.IgnoreSeverity);
    }

    private static bool Describes(DiagnosticResult result, Diagnostic diagnostic)
    {
        if (result.Id != diagnostic.Id || !result.HasLocation)
        {
            return false;
        }

        if (ChecksSeverity(result) && result.Severity != diagnostic.Severity)
        {
            return false;
        }

        var actual = diagnostic.Location.GetLineSpan();
        var location = result.Spans[0];
        var expected = location.Span;
        if (actual.Path != expected.Path || actual.StartLinePosition != expected.StartLinePosition)
        {
            return false;
        }

        return location.Options.HasFlag(DiagnosticLocationOptions.IgnoreLength)
            || actual.EndLinePosition == expected.EndLinePosition;
    }

    private async Task CheckFixesAndCompilationAsync(
        TestPoint point,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        foreach (var expected in point.OfferedFixes)
        {
            var finding = await FindAsync(expected.DiagnosticId, expected.Span, verifier, cancellationToken);
            var offered = await CodeFixApplication.GetActionsAsync(finding, definition.CodeFixes, cancellationToken);
            verifier.True(
                offered.Select(action => action.EquivalenceKey).SequenceEqual(expected.Keys),
                $"Expected the fixes {string.Join(", ", expected.Keys.Select(key => $"'{key}'"))} "
                + $"for {finding.Diagnostic}, offered: {CodeFixApplication.ListKeys(offered)}.");
        }

        foreach (var unavailable in point.UnavailableFixes)
        {
            var finding = await FindAsync(unavailable.DiagnosticId, unavailable.Span, verifier, cancellationToken);
            var offered = await CodeFixApplication.GetActionsAsync(finding, definition.CodeFixes, cancellationToken);
            var unexpected = offered.FirstOrDefault(action =>
                unavailable.Key is null || action.EquivalenceKey == unavailable.Key);
            verifier.True(
                unexpected is null,
                $"Expected no fix for {finding.Diagnostic}, but '{unexpected?.Title}' is offered.");
        }

        if (point.Compiles)
        {
            await CompileAsync(verifier, cancellationToken);
        }

        if (point.Output is { } output)
        {
            verifier.Equal(
                output,
                await RunProgramAsync(verifier, cancellationToken),
                "The program has another output.");
        }
    }

    private async Task ApplyAsync(FixStep step, IVerifier verifier, CancellationToken cancellationToken)
    {
        switch (step.Target)
        {
            case FixTarget.Spans(var targets):
                foreach (var target in targets)
                {
                    await ApplyOneAsync(step, target, verifier, cancellationToken);
                }

                break;
            case FixTarget.Single:
                await ApplyOneAsync(step, target: null, verifier, cancellationToken);
                break;
            case FixTarget.Each:
                await ApplyToEachAsync(step, verifier, cancellationToken);
                break;
            case FixTarget.All(var scope):
                await ApplyToAllAsync(step, scope, verifier, cancellationToken);
                break;
        }
    }

    private async Task ApplyOneAsync(
        FixStep step,
        TestSpan? target,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var finding = await FindAsync(step.DiagnosticId, target, verifier, cancellationToken);
        await ApplyToAsync(finding, step.Key, verifier, cancellationToken);
    }

    private async Task ApplyToEachAsync(FixStep step, IVerifier verifier, CancellationToken cancellationToken)
    {
        var findings = await FindAllAsync(step.DiagnosticId, verifier, cancellationToken);
        verifier.True(!findings.IsEmpty, $"There is no {step.DiagnosticId} to fix.");
        var lowestCount = findings.Length;
        var stalled = 0;
        while (!findings.IsEmpty)
        {
            verifier.True(
                stalled < MaxRepeatedFixes,
                $"{MaxRepeatedFixes} fixes did not reduce {step.DiagnosticId} below {lowestCount}.");
            await ApplyToAsync(findings[0], step.Key, verifier, cancellationToken);
            findings = await FindAllAsync(step.DiagnosticId, verifier, cancellationToken);
            if (findings.Length < lowestCount)
            {
                lowestCount = findings.Length;
                stalled = 0;
            }
            else
            {
                stalled++;
            }
        }
    }

    private async Task ApplyToAsync(
        Finding finding,
        string? key,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var action = await CodeFixApplication.SelectActionAsync(
            finding, definition.CodeFixes, key, verifier, cancellationToken);
        var changed = await CodeFixApplication.ApplyAsync(action, verifier, cancellationToken);
        await MoveToAsync(finding.Document.Project.Solution, changed, cancellationToken);
    }

    private async Task ApplyToAllAsync(
        FixStep step,
        FixAllScope scope,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var findings = await FindAllAsync(step.DiagnosticId, verifier, cancellationToken);
        verifier.True(!findings.IsEmpty, $"There is no {step.DiagnosticId} to fix.");
        var start = findings.FirstOrDefault(finding =>
                finding.Document.Project.Name == Current.Name
                && finding.Document.FilePath == Current.Sources[0].filename)
            ?? findings[0];
        var action = await CodeFixApplication.CreateFixAllAsync(
            start,
            definition.CodeFixes,
            step.Key,
            scope,
            (project, token) => GetProjectDiagnosticsAsync(project, verifier, token),
            verifier,
            cancellationToken);
        var changed = await CodeFixApplication.ApplyAsync(action, verifier, cancellationToken);
        await MoveToAsync(start.Document.Project.Solution, changed, cancellationToken);
    }

    /// <summary>Makes the changed solution current, and moves the spans along.</summary>
    private async Task MoveToAsync(Solution previous, Solution changed, CancellationToken cancellationToken)
    {
        var previousProjectIds = previous.ProjectIds.ToHashSet();
        var addedProject = changed.Projects.FirstOrDefault(project => !previousProjectIds.Contains(project.Id));
        if (addedProject is not null)
        {
            throw new NotSupportedException($"The fix adds project '{addedProject.Name}'.");
        }

        Current = await MoveToAsync(Current, previous, changed, cancellationToken);
        for (var index = 0; index < additionalProjects.Length; index++)
        {
            var moved = await MoveToAsync(additionalProjects[index], previous, changed, cancellationToken);
            additionalProjects = additionalProjects.SetItem(index, moved);
        }
    }

    private async Task<EvaluatedProjectState> MoveToAsync(
        EvaluatedProjectState state,
        Solution previous,
        Solution changed,
        CancellationToken cancellationToken)
    {
        var previousProject = previous.Projects.Single(project => project.Name == state.Name);
        var changedProject = changed.GetProject(previousProject.Id)
            ?? throw new NotSupportedException($"The fix removes project '{state.Name}'.");
        await EnsureProjectMetadataUnchangedAsync(previousProject, changedProject, cancellationToken);
        var handled = new HashSet<DocumentId>();
        var sources = ImmutableArray.CreateBuilder<(string, SourceText)>();
        foreach (var (path, _) in state.Sources)
        {
            var document = previousProject.Documents.Single(candidate => candidate.FilePath == path);
            handled.Add(document.Id);
            var edited = changedProject.GetDocument(document.Id);
            if (edited is null)
            {
                spans.Remove(state.Name, path);
                continue;
            }

            var changes = await edited.GetTextChangesAsync(document, cancellationToken);
            spans.Move(state.Name, path, changes.ToArray());
            var updatedPath = edited.FilePath ?? path;
            spans.Rename(state.Name, path, updatedPath);

            // Plain text discards the syntax tree built by the fix, as saving the file would.
            var text = await edited.GetTextAsync(cancellationToken);
            sources.Add((updatedPath, SourceText.From(text.ToString())));
        }

        foreach (var added in changedProject.Documents.Where(document => !handled.Contains(document.Id)))
        {
            var path = added.FilePath ?? added.Name;
            var text = await added.GetTextAsync(cancellationToken);
            sources.Add((path, SourceText.From(text.ToString())));
        }

        return state.WithSources(sources.ToImmutable());
    }

    private static async Task EnsureProjectMetadataUnchangedAsync(
        Project previous,
        Project changed,
        CancellationToken cancellationToken)
    {
        var previousConfigs = previous.AnalyzerConfigDocuments.ToArray();
        var changedConfigs = changed.AnalyzerConfigDocuments.ToArray();
        if (!previous.MetadataReferences.SequenceEqual(changed.MetadataReferences)
            || !previous.ProjectReferences.SequenceEqual(changed.ProjectReferences)
            || !Equals(previous.CompilationOptions, changed.CompilationOptions)
            || !Equals(previous.ParseOptions, changed.ParseOptions)
            || !previousConfigs.Select(doc => doc.Id).SequenceEqual(changedConfigs.Select(doc => doc.Id)))
        {
            throw new NotSupportedException(
                $"The fix changes project metadata, options, or analyzer config in '{previous.Name}', which fix chains do not preserve.");
        }

        foreach (var previousConfig in previousConfigs)
        {
            var changedConfig = changed.GetAnalyzerConfigDocument(previousConfig.Id)!;
            var before = await previousConfig.GetTextAsync(cancellationToken);
            var after = await changedConfig.GetTextAsync(cancellationToken);
            if (!before.ContentEquals(after))
            {
                throw new NotSupportedException(
                    $"The fix edits analyzer config '{previousConfig.FilePath}', which fix chains do not preserve.");
            }
        }
    }

    private async Task<Finding> FindAsync(
        string id,
        TestSpan? span,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var findings = await FindAllAsync(id, verifier, cancellationToken);
        if (span is null)
        {
            verifier.True(findings.Length == 1, $"Expected a single {id}, found {findings.Length}.{List(findings)}");
            return findings[0];
        }

        var target = FindSpan(span, verifier);
        var finding = findings.FirstOrDefault(candidate => target.IsAt(candidate.Document, candidate.Diagnostic.Location));
        verifier.True(finding is not null, $"There is no {id} at '{span.Text}'.{List(findings)}");
        return finding!;
    }

    private async Task<ImmutableArray<Finding>> FindAllAsync(
        string id,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var project = await CreateProjectAsync(Current, additionalProjects, cancellationToken);
        var diagnostics = await GetSolutionDiagnosticsAsync(project.Solution, verifier, cancellationToken);
        return diagnostics
            .Where(diagnostic => diagnostic.Id == id && diagnostic.Location.IsInSource)
            .Select(diagnostic => new Finding(project.Solution.GetDocument(diagnostic.Location.SourceTree)!, diagnostic))
            .ToImmutableArray();
    }

    private async Task<ImmutableArray<Diagnostic>> GetProjectDiagnosticsAsync(
        Project project,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var compilation = (await project.GetCompilationAsync(cancellationToken))!;
        var withAnalyzers = compilation.WithAnalyzers(definition.Analyzers, project.AnalyzerOptions);
        var reported = await withAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken);
        var diagnostics = reported
            .Where(diagnostic => !diagnostic.IsSuppressed)
            .ToImmutableArray();
        var crash = diagnostics.FirstOrDefault(diagnostic => diagnostic.Id == AnalyzerCrashId);
        verifier.True(crash is null, $"An analyzer failed: {crash}");
        return diagnostics;
    }

    private async Task<ImmutableArray<Diagnostic>> GetSolutionDiagnosticsAsync(
        Solution solution,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var reported = await GetSortedDiagnosticsAsync(
            solution, definition.Analyzers, [], CompilerDiagnostics.None, verifier, cancellationToken);
        var diagnostics = reported
            .Select(result => result.diagnostic)
            .Where(diagnostic => !diagnostic.IsSuppressed)
            .ToImmutableArray();
        var crash = diagnostics.FirstOrDefault(diagnostic => diagnostic.Id == AnalyzerCrashId);
        verifier.True(crash is null, $"An analyzer failed: {crash}");
        return diagnostics;
    }

    private TrackedSpan FindSpan(TestSpan span, IVerifier verifier)
    {
        var (found, problem) = spans.Find(span);
        verifier.True(found is not null, problem);
        return found!;
    }

    private DiagnosticResult At(DiagnosticResult result, TrackedSpan span)
    {
        var project = additionalProjects
            .Prepend(Current)
            .Single(candidate => candidate.Name == span.ProjectName);
        var text = project.Sources.First(source => source.filename == span.Path).content;
        return At(result, new FileLinePositionSpan(span.Path, text.Lines.GetLinePositionSpan(span.Span)));
    }

    private static DiagnosticResult At(DiagnosticResult result, FileLinePositionSpan location)
    {
        var start = location.StartLinePosition;
        var end = location.EndLinePosition;
        return result.WithSpan(
            location.Path,
            start.Line + 1,
            start.Character + 1,
            end.Line + 1,
            end.Character + 1);
    }

    private static (string Path, SourceText Text) WithoutMarkup((string filename, SourceText content) source)
    {
        TestFileMarkupParser.GetSpans(
            source.content.ToString(),
            out var text,
            out ImmutableDictionary<string, ImmutableArray<TextSpan>> _);
        return (source.filename, SourceText.From(text));
    }

    private static string List(IEnumerable<Finding> findings)
    {
        return string.Concat(findings.Select(finding => Environment.NewLine + finding.Diagnostic));
    }

    private async Task<Compilation> CompileAsync(IVerifier verifier, CancellationToken cancellationToken)
    {
        var project = await CreateProjectAsync(Current, additionalProjects, cancellationToken);
        var compilation = (await project.GetCompilationAsync(cancellationToken))!;
        var errors = await GetAllCompilerErrorsAsync(project.Solution, cancellationToken);

        verifier.True(errors.IsEmpty, "Expected the source to compile:" + Environment.NewLine
            + string.Join(Environment.NewLine, errors));
        return compilation;
    }

    private static async Task<ImmutableArray<Diagnostic>> GetAllCompilerErrorsAsync(
        Solution solution,
        CancellationToken cancellationToken)
    {
        var errors = ImmutableArray.CreateBuilder<Diagnostic>();
        foreach (var project in solution.Projects)
        {
            var compilation = (await project.GetCompilationAsync(cancellationToken))!;
            errors.AddRange(TestProgram.GetErrors(compilation));
        }

        return errors.ToImmutable();
    }

    private async Task<string> RunProgramAsync(IVerifier verifier, CancellationToken cancellationToken)
    {
        return await TestProgram.RunAsync(await CompileAsync(verifier, cancellationToken), cancellationToken);
    }

    private async Task<TestOutcome> CreateOutcomeAsync(CancellationToken cancellationToken)
    {
        var project = await CreateProjectAsync(Current, additionalProjects, cancellationToken);
        var document = project.Documents.First();
        return new TestOutcome(
            document,
            (await document.GetTextAsync(cancellationToken)).ToString(),
            await GetSolutionDiagnosticsAsync(project.Solution, Verify, cancellationToken),
            await GetAllCompilerErrorsAsync(project.Solution, cancellationToken),
            originalOutput);
    }
}
