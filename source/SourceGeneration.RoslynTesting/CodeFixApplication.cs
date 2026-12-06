using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Testing;

namespace SourceGeneration.Testing;

/// <summary>A reported diagnostic and the document it is in.</summary>
internal sealed record Finding(Document Document, Diagnostic Diagnostic);

/// <summary>Selects and applies the fixes that providers offer.</summary>
internal static class CodeFixApplication
{
    public static async Task<ImmutableArray<CodeAction>> GetActionsAsync(
        Finding finding,
        IEnumerable<CodeFixProvider> providers,
        CancellationToken cancellationToken)
    {
        var offered = await GetOfferedActionsAsync(finding, providers, cancellationToken);
        return offered.Select(item => item.Action).ToImmutableArray();
    }

    private static async Task<ImmutableArray<OfferedAction>> GetOfferedActionsAsync(
        Finding finding,
        IEnumerable<CodeFixProvider> providers,
        CancellationToken cancellationToken)
    {
        var actions = ImmutableArray.CreateBuilder<OfferedAction>();
        foreach (var provider in providers.Where(provider => CanFix(provider, finding)))
        {
            var context = new CodeFixContext(
                finding.Document,
                finding.Diagnostic,
                (action, _) => actions.Add(new OfferedAction(provider, action)),
                cancellationToken);
            await provider.RegisterCodeFixesAsync(context);
        }

        return actions.ToImmutable();
    }

    public static string ListKeys(IEnumerable<CodeAction> actions)
    {
        var keys = string.Join(", ", actions.Select(action => $"'{action.EquivalenceKey}'"));
        return keys.Length == 0 ? "none" : keys;
    }

    /// <summary>Selects the fix with the key, or the only one if there is no key.</summary>
    public static async Task<CodeAction> SelectActionAsync(
        Finding finding,
        IEnumerable<CodeFixProvider> providers,
        string? key,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        return (await SelectOfferedAsync(finding, providers, key, verifier, cancellationToken)).Action;
    }

    public static async Task<CodeAction> CreateFixAllAsync(
        Finding finding,
        IEnumerable<CodeFixProvider> providers,
        string? key,
        FixAllScope scope,
        Func<Project, CancellationToken, Task<ImmutableArray<Diagnostic>>> getDiagnostics,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var eligible = providers.Where(provider => CanFix(provider, finding)).ToArray();
        CodeFixProvider provider;
        if (key is null)
        {
            var selected = await SelectOfferedAsync(finding, eligible, key: null, verifier, cancellationToken);
            provider = selected.Provider;
            key = selected.Action.EquivalenceKey;
        }
        else
        {
            var offered = await GetOfferedActionsAsync(finding, eligible, cancellationToken);
            var matching = offered.Where(item => item.Action.EquivalenceKey == key).ToArray();
            verifier.True(
                matching.Length <= 1,
                $"Expected a single fix '{key}' for {finding.Diagnostic}, offered: {ListKeys(offered.Select(item => item.Action))}.");
            provider = matching.Length == 1
                ? matching[0].Provider
                : eligible.First();
        }

        var context = new FixAllContext(
            finding.Document,
            provider,
            scope,
            key,
            [finding.Diagnostic.Id],
            new ReportedDiagnostics(finding.Diagnostic.Id, getDiagnostics),
            cancellationToken);
        var fixAll = provider.GetFixAllProvider();
        verifier.True(fixAll is not null, $"{provider.GetType().Name} doesn't support Fix All.");
        var action = await fixAll!.GetFixAsync(context);
        verifier.True(action is not null, $"Fix All offers nothing for {finding.Diagnostic.Id}.");
        return action!;
    }

    private static async Task<OfferedAction> SelectOfferedAsync(
        Finding finding,
        IEnumerable<CodeFixProvider> providers,
        string? key,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var offered = await GetOfferedActionsAsync(finding, providers, cancellationToken);
        var matching = offered.Where(item => key is null || item.Action.EquivalenceKey == key).ToArray();
        var requested = key is null ? "a single fix" : $"a single fix '{key}'";
        verifier.True(
            matching.Length == 1,
            $"Expected {requested} for {finding.Diagnostic}, offered: {ListKeys(offered.Select(item => item.Action))}.");
        return matching[0];
    }

    private sealed record OfferedAction(CodeFixProvider Provider, CodeAction Action);

    public static async Task<Solution> ApplyAsync(
        CodeAction action,
        IVerifier verifier,
        CancellationToken cancellationToken)
    {
        var operations = await action.GetOperationsAsync(cancellationToken);
        var changes = operations.OfType<ApplyChangesOperation>().ToArray();
        verifier.True(changes.Length == 1, $"Expected '{action.Title}' to change the solution once.");
        return changes[0].ChangedSolution;
    }

    private static bool CanFix(CodeFixProvider provider, Finding finding)
    {
        return provider.FixableDiagnosticIds.Contains(finding.Diagnostic.Id);
    }

    /// <summary>Analyzes whichever project Fix All asks about, which may be partly fixed already.</summary>
    private sealed class ReportedDiagnostics(
        string id,
        Func<Project, CancellationToken, Task<ImmutableArray<Diagnostic>>> getDiagnostics)
        : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken)
        {
            var diagnostics = await getDiagnostics(project, cancellationToken);
            return diagnostics.Where(diagnostic => diagnostic.Id == id);
        }

        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document,
            CancellationToken cancellationToken)
        {
            var tree = await document.GetSyntaxTreeAsync(cancellationToken);
            var diagnostics = await GetAllDiagnosticsAsync(document.Project, cancellationToken);
            return diagnostics.Where(diagnostic => diagnostic.Location.SourceTree == tree);
        }

        public override async Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken)
        {
            var diagnostics = await GetAllDiagnosticsAsync(project, cancellationToken);
            return diagnostics.Where(diagnostic => !diagnostic.Location.IsInSource);
        }
    }
}
