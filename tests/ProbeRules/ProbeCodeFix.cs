using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;

namespace ProbeRules;

[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ProbeCodeFix))]
[Shared]
public sealed class ProbeCodeFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
        ImmutableArray.Create(ProbeAnalyzer.FixableRule.Id);

    public override FixAllProvider GetFixAllProvider()
    {
        return WellKnownFixAllProviders.BatchFixer;
    }

    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        context.RegisterCodeFix(
            CodeAction.Create(
                "Remove the suffix",
                async cancellationToken =>
                {
                    var root = await context.Document
                        .GetSyntaxRootAsync(cancellationToken)
                        .ConfigureAwait(false);
                    var name = root!.FindToken(context.Span.Start);
                    var text = name.ValueText;
                    var shortened = SyntaxFactory.Identifier(
                        name.LeadingTrivia,
                        text.Substring(0, text.Length - ProbeAnalyzer.FixableSuffix.Length),
                        name.TrailingTrivia);
                    return context.Document.WithSyntaxRoot(root.ReplaceToken(name, shortened));
                },
                equivalenceKey: nameof(ProbeCodeFix)),
            context.Diagnostics);
        return Task.CompletedTask;
    }
}
