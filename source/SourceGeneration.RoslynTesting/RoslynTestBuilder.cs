using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SourceGeneration.Testing;

/// <summary>Configures the source and the project of a test.</summary>
public abstract class RoslynTestBuilder<TSelf> : TestExpectations<TSelf>
    where TSelf : RoslynTestBuilder<TSelf>
{
    private protected RoslynTestBuilder(TestDefinition definition)
    {
        Definition = definition;
    }

    private protected TestDefinition Definition { get; private set; }

    /// <summary>What is expected of the original source.</summary>
    private protected TestPoint Original { get; private set; } = new();

    public TSelf InProject(RoslynTestProject value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Define(Definition with { Project = value });
    }

    public TSelf WithSource(TestCode value)
    {
        return WithSource(path: null, value);
    }

    /// <summary>Sets the source, which may contain named spans.</summary>
    public TSelf WithSource(string value)
    {
        return WithSource(TestCode.Create(value));
    }

    /// <summary>Sets the source and the path of its file, such as <c>/Form.g.cs</c>.</summary>
    public TSelf WithSource(string? path, TestCode value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Define(Definition with { Source = new TestSource(path, value) });
    }

    /// <inheritdoc cref="WithSource(string, TestCode)"/>
    public TSelf WithSource(string? path, string value)
    {
        return WithSource(path, TestCode.Create(value));
    }

    public TSelf WithAdditionalSource(string path, TestCode value)
    {
        var source = CreateFile(path, value);
        return Define(Definition with { AdditionalSources = Definition.AdditionalSources.Add(source) });
    }

    /// <inheritdoc cref="WithAdditionalSource(string, TestCode)"/>
    public TSelf WithAdditionalSource(string path, string value)
    {
        return WithAdditionalSource(path, TestCode.Create(value));
    }

    /// <summary>
    /// Adds a file in a project of its own, which has the same references and options but doesn't
    /// see the other sources.
    /// </summary>
    public TSelf WithAdditionalProject(string path, TestCode value)
    {
        var source = CreateFile(path, value);
        return Define(Definition with { AdditionalProjects = Definition.AdditionalProjects.Add(source) });
    }

    /// <inheritdoc cref="WithAdditionalProject(string, TestCode)"/>
    public TSelf WithAdditionalProject(string path, string value)
    {
        return WithAdditionalProject(path, TestCode.Create(value));
    }

    /// <summary>Adds the root <c>.editorconfig</c>.</summary>
    public TSelf WithEditorConfig(string value)
    {
        return WithConfigFile(TestDefinition.EditorConfigPath, value);
    }

    /// <summary>
    /// Adds a <c>.globalconfig</c>, which also supplies MSBuild properties to analyzers as
    /// <c>build_property.Name = value</c>.
    /// </summary>
    public TSelf WithGlobalConfig(string value)
    {
        return WithConfigFile(TestDefinition.GlobalConfigPath, value);
    }

    /// <summary>Sets the <c>.editorconfig</c> severity of every rule reported by the primary analyzer.</summary>
    public TSelf WithSeverity(ReportDiagnostic severity)
    {
        var ids = Definition.Analyzers[0].SupportedDiagnostics
            .Select(rule => rule.Id)
            .Distinct(StringComparer.Ordinal);
        return Configure(options => options.WithSeverity(ids, severity));
    }

    /// <summary>Sets the <c>.editorconfig</c> severity of a rule.</summary>
    public TSelf WithSeverity(DiagnosticDescriptor rule, ReportDiagnostic severity)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return WithSeverity(rule.Id, severity);
    }

    /// <summary>Sets the <c>.editorconfig</c> severity of a diagnostic ID.</summary>
    public TSelf WithSeverity(string diagnosticId, ReportDiagnostic severity)
    {
        return Configure(options => options.WithSeverity(diagnosticId, severity));
    }

    /// <summary>Sets an <c>.editorconfig</c> option under <c>[*.cs]</c>.</summary>
    public TSelf WithOption(string key, string value)
    {
        return Configure(options => options.With(key, value));
    }

    /// <summary>
    /// Sets a rule-scoped <c>.editorconfig</c> option (<c>dotnet_code_quality.{rule.Id}.{name}</c>)
    /// under <c>[*.cs]</c>.
    /// </summary>
    public TSelf WithOption(DiagnosticDescriptor rule, string name, string value)
    {
        return Configure(options => options.With(rule, name, value));
    }

    /// <summary>Sets an MSBuild build property in <c>.globalconfig</c> (<c>build_property.{name}</c>).</summary>
    public TSelf WithBuildProperty(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var entry = EditorConfigOptions.CreateEntry($"build_property.{name}", value);
        return Define(Definition with { GlobalConfigOptions = Definition.GlobalConfigOptions.Add(entry) });
    }

    public TSelf WithAdditionalAnalyzers(params DiagnosticAnalyzer[] values)
    {
        return Define(Definition with { Analyzers = Definition.Analyzers.AddRange(values) });
    }

    /// <summary>Accepts source which doesn't compile.</summary>
    public TSelf AllowCompilerErrors()
    {
        return Define(Definition with { AllowsCompilerErrors = true });
    }

    private protected TSelf Define(TestDefinition value)
    {
        Definition = value;
        return (TSelf)this;
    }

    private protected sealed override TSelf Expect(Func<TestPoint, TestPoint> change)
    {
        Original = change(Original);
        return (TSelf)this;
    }

    private TSelf Configure(Func<EditorConfigOptions, EditorConfigOptions> change)
    {
        return Define(Definition with { EditorConfigOptions = change(Definition.EditorConfigOptions) });
    }

    private TSelf WithConfigFile(string path, string value)
    {
        var file = CreateFile(path, TestCode.Create(value));
        return Define(Definition with { ConfigFiles = Definition.ConfigFiles.Add(file) });
    }

    private static TestSource CreateFile(string path, TestCode value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return new TestSource(TestSource.Root(path), value);
    }
}
