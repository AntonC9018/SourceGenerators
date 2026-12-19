using System;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using SourceGeneration.Testing.LocalNuGet;

namespace SourceGeneration.Testing;

/// <summary>
/// Tests an analyzer package in a project which is restored, built and formatted by dotnet. A source
/// that declares no diagnostics is expected to have none.
/// </summary>
public sealed class AnalyzerPackageTestBuilder
    : AnalyzerPackageExpectations<AnalyzerPackageTestBuilder>
{
    private PackageTestDefinition definition;
    private PackageTestPoint original = new() { Diagnostics = [] };

    private AnalyzerPackageTestBuilder(PackageTestDefinition definition)
    {
        this.definition = definition;
    }

    /// <summary>Tests the package of a project. The path starts at the repository root.</summary>
    /// <param name="packageProject">The project that packs the analyzers.</param>
    /// <param name="tester">
    /// Supplies the package. By default the project is packed in the repository of the calling file.
    /// </param>
    /// <param name="callerFilePath">Filled in by the compiler.</param>
    /// <param name="callerMemberName">Filled in by the compiler. Names the temporary directory.</param>
    public static AnalyzerPackageTestBuilder For(
        string packageProject,
        LocalNuGetPackageTester? tester = null,
        [CallerFilePath] string callerFilePath = "",
        [CallerMemberName] string callerMemberName = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageProject);

        return new AnalyzerPackageTestBuilder(
            new PackageTestDefinition(callerMemberName, packageProject, callerFilePath, tester));
    }

    public AnalyzerPackageTestBuilder InProject(ConsumerProject value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Define(definition with { Project = value });
    }

    /// <summary>Adds the main source, <c>Source.cs</c>.</summary>
    public AnalyzerPackageTestBuilder WithSource(TestCode value)
    {
        return WithSource(ConsumerFile.MainSource, value);
    }

    /// <inheritdoc cref="WithSource(TestCode)"/>
    public AnalyzerPackageTestBuilder WithSource(string value)
    {
        return WithSource(TestCode.Create(value));
    }

    /// <summary>Adds a source at a path in the project.</summary>
    public AnalyzerPackageTestBuilder WithSource(string path, TestCode value)
    {
        return Expect(point => point.WithSource(new ConsumerFile(path, value)));
    }

    /// <inheritdoc cref="WithSource(string, TestCode)"/>
    public AnalyzerPackageTestBuilder WithSource(string path, string value)
    {
        return WithSource(path, TestCode.Create(value));
    }

    /// <summary>Lets the consumer restore the dependencies of the package from nuget.org.</summary>
    public AnalyzerPackageTestBuilder AllowNuGetOrg()
    {
        return Define(definition with { AllowsNuGetOrg = true });
    }

    /// <summary>
    /// Adds a project which the consumer references. It doesn't reference the tested package, and its
    /// diagnostics are not checked.
    /// </summary>
    public AnalyzerPackageTestBuilder WithAdditionalProject(string name, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(source);
        if (name == ConsumerFiles.ProjectName || name != Path.GetFileName(name))
        {
            throw new ArgumentException($"'{name}' cannot name an additional project.", nameof(name));
        }

        return Define(definition with
        {
            AdditionalProjects = definition.AdditionalProjects.Add(new AdditionalProject(name, source)),
        });
    }

    /// <summary>
    /// Reports these rules as warnings, and turns off every other analyzer rule, including those which
    /// the global configuration of the package sets. More specific options win.
    /// </summary>
    public AnalyzerPackageTestBuilder WithOnlyRules(params DiagnosticDescriptor[] rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return WithOnlyRules(Array.ConvertAll(rules, rule => rule.Id));
    }

    /// <inheritdoc cref="WithOnlyRules(DiagnosticDescriptor[])"/>
    public AnalyzerPackageTestBuilder WithOnlyRules(params string[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        return Define(definition with { OnlyRules = [.. ids] });
    }

    /// <summary>Sets the severity of a rule in <c>.editorconfig</c>.</summary>
    public AnalyzerPackageTestBuilder WithSeverity(DiagnosticDescriptor rule, ReportDiagnostic severity)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return WithSeverity(rule.Id, severity);
    }

    /// <inheritdoc cref="WithSeverity(DiagnosticDescriptor, ReportDiagnostic)"/>
    public AnalyzerPackageTestBuilder WithSeverity(string id, ReportDiagnostic severity)
    {
        return Configure(options => options.WithSeverity(id, severity));
    }

    /// <summary>Sets an option for C# files in <c>.editorconfig</c>.</summary>
    public AnalyzerPackageTestBuilder WithOption(string key, string value)
    {
        return Configure(options => options.With(key, value));
    }

    /// <summary>Sets an option of one rule: <c>dotnet_code_quality.{rule.Id}.{name}</c>.</summary>
    public AnalyzerPackageTestBuilder WithOption(DiagnosticDescriptor rule, string name, string value)
    {
        return Configure(options => options.With(rule, name, value));
    }

    /// <summary>Sets a property of the consumer project.</summary>
    public AnalyzerPackageTestBuilder WithBuildProperty(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);

        return Define(definition with
        {
            BuildProperties = definition.BuildProperties.SetItem(name, value),
        });
    }

    /// <summary>
    /// Starts the <c>.editorconfig</c> with a file of the package, for packages which ask their users
    /// to copy one.
    /// </summary>
    public AnalyzerPackageTestBuilder WithEditorConfigFromPackage(string entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);

        return Define(definition with { EditorConfigEntry = entry });
    }

    /// <summary>
    /// Expects that <c>.editorconfig</c> can turn the declared rules off, and make them warnings or
    /// errors, and that <c>-warnaserror</c> makes the build fail because of them.
    /// </summary>
    public AnalyzerPackageTestBuilder ExpectConfigurableSeverity()
    {
        return Expect(point => point with { HasConfigurableSeverity = true });
    }

    /// <summary>Expects that <c>dotnet format</c> changes nothing for these rules.</summary>
    public AnalyzerPackageTestBuilder ExpectNoFix(params DiagnosticDescriptor[] rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return ExpectNoFix(Array.ConvertAll(rules, rule => rule.Id));
    }

    /// <inheritdoc cref="ExpectNoFix(DiagnosticDescriptor[])"/>
    public AnalyzerPackageTestBuilder ExpectNoFix(params string[] ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Length == 0)
        {
            throw new ArgumentException("Select at least one rule.", nameof(ids));
        }

        return Expect(point => point with { UnfixableRules = point.UnfixableRules.AddRange(ids) });
    }

    private protected override AnalyzerPackageTestBuilder Expect(
        Func<PackageTestPoint, PackageTestPoint> change)
    {
        original = change(original);
        return this;
    }

    private protected override AnalyzerPackageTest Build()
    {
        return new AnalyzerPackageTest(definition, [original]);
    }

    private AnalyzerPackageTestBuilder Configure(
        Func<EditorConfigOptions, EditorConfigOptions> change)
    {
        return Define(definition with { Options = change(definition.Options) });
    }

    private AnalyzerPackageTestBuilder Define(PackageTestDefinition value)
    {
        definition = value;
        return this;
    }
}
