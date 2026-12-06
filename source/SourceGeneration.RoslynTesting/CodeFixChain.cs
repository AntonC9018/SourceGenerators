using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Testing;

namespace SourceGeneration.Testing;

/// <summary>
/// Fixes applied to test source one after another. Instances are immutable, so a chain can be
/// continued in several ways. Each expectation applies to the source at that point of the chain;
/// anything without an expectation is not checked.
/// </summary>
public sealed class CodeFixChain<TVerifier> : TestExpectations<CodeFixChain<TVerifier>>
    where TVerifier : IVerifier, new()
{
    private readonly TestDefinition definition;
    private readonly ImmutableArray<TestPoint> points;

    internal CodeFixChain(TestDefinition definition, ImmutableArray<TestPoint> points)
    {
        this.definition = definition;
        this.points = points;
    }

    /// <summary>
    /// Applies a fix for the rule. The key selects an offered fix, and is required when there are
    /// several.
    /// </summary>
    public CodeFixSelection<TVerifier> Fix(DiagnosticDescriptor rule, string? equivalenceKey = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return Fix(rule.Id, equivalenceKey);
    }

    /// <inheritdoc cref="Fix(DiagnosticDescriptor, string)"/>
    public CodeFixSelection<TVerifier> Fix(string id, string? equivalenceKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return new CodeFixSelection<TVerifier>(this, id, equivalenceKey);
    }

    /// <summary>
    /// Expects that the finding at the span, or the only finding of the rule, offers exactly these
    /// fixes in this order.
    /// </summary>
    public CodeFixChain<TVerifier> ExpectFixes(
        DiagnosticDescriptor rule,
        TestSpan? span,
        params string[] equivalenceKeys)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectFixes(rule.Id, span, equivalenceKeys);
    }

    /// <inheritdoc cref="ExpectFixes(DiagnosticDescriptor, TestSpan, string[])"/>
    public CodeFixChain<TVerifier> ExpectFixes(string id, TestSpan? span, params string[] equivalenceKeys)
    {
        return Expect(point => point.WithOfferedFixes(id, span, equivalenceKeys));
    }

    /// <summary>
    /// Expects that the finding at the span, or the only finding of the rule, offers no fix. With a
    /// key, only that fix must not be offered.
    /// </summary>
    public CodeFixChain<TVerifier> ExpectNoFix(
        DiagnosticDescriptor rule,
        TestSpan? span = null,
        string? equivalenceKey = null)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return ExpectNoFix(rule.Id, span, equivalenceKey);
    }

    /// <inheritdoc cref="ExpectNoFix(DiagnosticDescriptor, TestSpan, string)"/>
    public CodeFixChain<TVerifier> ExpectNoFix(
        string id,
        TestSpan? span = null,
        string? equivalenceKey = null)
    {
        return Expect(point => point.WithUnavailableFix(id, span, equivalenceKey));
    }

    /// <summary>
    /// Expects <c>public static string C.Run()</c> to return the same as in the original source.
    /// </summary>
    public CodeFixChain<TVerifier> ExpectSameOutput()
    {
        return Expect(point => point with { HasSameOutput = true });
    }

    public async Task<TestOutcome> RunAsync()
    {
        return await RoslynTest<TVerifier>.Create(definition, points).RunToOutcomeAsync();
    }

    internal CodeFixChain<TVerifier> Then(FixStep step)
    {
        return new CodeFixChain<TVerifier>(definition, points.Add(new TestPoint { Fix = step }));
    }

    private protected override CodeFixChain<TVerifier> Expect(Func<TestPoint, TestPoint> change)
    {
        var last = points.Length - 1;
        return new CodeFixChain<TVerifier>(definition, points.SetItem(last, change(points[last])));
    }
}

/// <summary>Chooses the findings that a fix is applied to.</summary>
public sealed class CodeFixSelection<TVerifier>
    where TVerifier : IVerifier, new()
{
    private readonly CodeFixChain<TVerifier> chain;
    private readonly string diagnosticId;
    private readonly string? equivalenceKey;

    internal CodeFixSelection(CodeFixChain<TVerifier> chain, string diagnosticId, string? equivalenceKey)
    {
        this.chain = chain;
        this.diagnosticId = diagnosticId;
        this.equivalenceKey = equivalenceKey;
    }

    /// <summary>Fixes the findings at these spans, one after another.</summary>
    public CodeFixChain<TVerifier> On(params TestSpan[] spans)
    {
        if (spans.Length == 0)
        {
            throw new ArgumentException("Name at least one span to fix.", nameof(spans));
        }

        return Apply(new FixTarget.Spans([.. spans]));
    }

    /// <summary>Fixes the only finding. Fails if there are several.</summary>
    public CodeFixChain<TVerifier> OnSingle()
    {
        return Apply(new FixTarget.Single());
    }

    /// <summary>Fixes the first finding, repeatedly, until there are none.</summary>
    public CodeFixChain<TVerifier> OnEach()
    {
        return Apply(new FixTarget.Each());
    }

    /// <summary>Runs Fix All.</summary>
    public CodeFixChain<TVerifier> OnAll(FixAllScope scope = FixAllScope.Document)
    {
        return Apply(new FixTarget.All(scope));
    }

    private CodeFixChain<TVerifier> Apply(FixTarget target)
    {
        return chain.Then(new FixStep(diagnosticId, equivalenceKey, target));
    }
}
