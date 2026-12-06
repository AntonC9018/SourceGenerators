using System;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;

namespace SourceGeneration.Testing;

public static class CodeFixTestBuilder
{
    public static CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier> For<
        TAnalyzer,
        TCodeFix,
        TVerifier>()
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TCodeFix : CodeFixProvider, new()
        where TVerifier : IVerifier, new()
    {
        return new CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier>();
    }
}

public sealed class CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier>
    : RoslynTestBuilder<CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier>>
    where TAnalyzer : DiagnosticAnalyzer, new()
    where TCodeFix : CodeFixProvider, new()
    where TVerifier : IVerifier, new()
{
    private string? fixedCode;
    private string? equivalenceKey;

    public CodeFixTestBuilder()
        : this(project: null)
    {
    }

    public CodeFixTestBuilder(RoslynTestProject? project)
        : base(new TestDefinition(project, [new TAnalyzer()], [new TCodeFix()]))
    {
    }

    /// <summary>
    /// Sets the code after all fixes. Roslyn testing then also checks Fix All in every scope and
    /// that the fixed code compiles. The key selects one of several offered fixes.
    /// </summary>
    public CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier> WithFixedCode(
        string value,
        string? equivalenceKey = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        fixedCode = value;
        this.equivalenceKey = equivalenceKey;
        return this;
    }

    public CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier> WithAdditionalCodeFixes(
        params CodeFixProvider[] values)
    {
        return Define(Definition with { CodeFixes = Definition.CodeFixes.AddRange(values) });
    }

    /// <inheritdoc cref="CodeFixChain{TVerifier}.ExpectFixes(DiagnosticDescriptor, TestSpan, string[])"/>
    public CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier> ExpectFixes(
        DiagnosticDescriptor rule,
        TestSpan? span,
        params string[] equivalenceKeys)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectFixes(rule.Id, span, equivalenceKeys);
    }

    /// <inheritdoc cref="CodeFixChain{TVerifier}.ExpectFixes(DiagnosticDescriptor, TestSpan, string[])"/>
    public CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier> ExpectFixes(
        string id,
        TestSpan? span,
        params string[] equivalenceKeys)
    {
        return Expect(point => point.WithOfferedFixes(id, span, equivalenceKeys));
    }

    /// <inheritdoc cref="CodeFixChain{TVerifier}.ExpectNoFix(DiagnosticDescriptor, TestSpan, string)"/>
    public CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier> ExpectNoFix(
        DiagnosticDescriptor rule,
        TestSpan? span = null,
        string? equivalenceKey = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectNoFix(rule.Id, span, equivalenceKey);
    }

    /// <inheritdoc cref="CodeFixChain{TVerifier}.ExpectNoFix(DiagnosticDescriptor, TestSpan, string)"/>
    public CodeFixTestBuilder<TAnalyzer, TCodeFix, TVerifier> ExpectNoFix(
        string id,
        TestSpan? span = null,
        string? equivalenceKey = null)
    {
        return Expect(point => point.WithUnavailableFix(id, span, equivalenceKey));
    }

    /// <inheritdoc cref="CodeFixChain{TVerifier}.Fix(DiagnosticDescriptor, string)"/>
    public CodeFixSelection<TVerifier> Fix(DiagnosticDescriptor rule, string? equivalenceKey = null)
    {
        return CreateChain().Fix(rule, equivalenceKey);
    }

    /// <inheritdoc cref="CodeFixChain{TVerifier}.Fix(DiagnosticDescriptor, string)"/>
    public CodeFixSelection<TVerifier> Fix(string id, string? equivalenceKey = null)
    {
        return CreateChain().Fix(id, equivalenceKey);
    }

    public async Task<TestOutcome> RunAsync()
    {
        if (fixedCode is null && !Original.HasExpectations)
        {
            throw new InvalidOperationException(
                "Configure fixed code, apply a fix, or declare an expectation before running the code fix test.");
        }

        if (fixedCode is null)
        {
            return await CreateChain().RunAsync();
        }

        return await RoslynTest<TVerifier>
            .CreatePinned(Definition, Original, fixedCode, equivalenceKey)
            .RunToOutcomeAsync();
    }

    private CodeFixChain<TVerifier> CreateChain()
    {
        return new CodeFixChain<TVerifier>(Definition, [Original]);
    }
}
