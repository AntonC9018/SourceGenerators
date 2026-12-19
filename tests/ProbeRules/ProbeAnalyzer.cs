using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace ProbeRules;

/// <summary>Reports classes by the end of their name.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProbeAnalyzer : DiagnosticAnalyzer
{
    public const string FixableSuffix = "Bad";
    public const string ConfiguredSuffix = "Configured";

    private const string SuffixProperty = "build_property.ProbeSuffix";

    /// <summary>Has a fix that removes the suffix.</summary>
    public static readonly DiagnosticDescriptor FixableRule = CreateRule("PROBE001", isEnabled: true);

    /// <summary>Uses the suffix in the MSBuild property <c>ProbeSuffix</c>.</summary>
    public static readonly DiagnosticDescriptor ManualRule = CreateRule("PROBE002", isEnabled: true);

    /// <summary>Is turned on by the global configuration of the package.</summary>
    public static readonly DiagnosticDescriptor ConfiguredRule = CreateRule("PROBE003", isEnabled: false);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(FixableRule, ManualRule, ConfiguredRule);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterSyntaxNodeAction(AnalyzeClass, SyntaxKind.ClassDeclaration);
    }

    private static void AnalyzeClass(SyntaxNodeAnalysisContext context)
    {
        var identifier = ((ClassDeclarationSyntax) context.Node).Identifier;
        Report(FixableRule, FixableSuffix);
        Report(ConfiguredRule, ConfiguredSuffix);

        var options = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
        if (options.TryGetValue(SuffixProperty, out var suffix) && suffix.Length != 0)
        {
            Report(ManualRule, suffix);
        }

        void Report(DiagnosticDescriptor rule, string end)
        {
            if (identifier.ValueText.EndsWith(end, System.StringComparison.Ordinal))
            {
                context.ReportDiagnostic(Diagnostic.Create(rule, identifier.GetLocation()));
            }
        }
    }

    private static DiagnosticDescriptor CreateRule(string id, bool isEnabled)
    {
        return new DiagnosticDescriptor(
            id,
            "Rename the class",
            "Rename this class",
            "Naming",
            DiagnosticSeverity.Warning,
            isEnabled);
    }
}
