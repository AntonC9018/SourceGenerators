using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SourceGeneration.Testing;

/// <summary>
/// The compilation that test source belongs to. Instances are immutable.
/// </summary>
public sealed record RoslynTestProject
{
    private RoslynTestProject(ImmutableArray<MetadataReference> references)
    {
        References = references;
    }

    /// <summary>
    /// A project which references the running .NET platform, so tests restore no reference packages
    /// and can execute the compiled source.
    /// </summary>
    public static RoslynTestProject RunningPlatform { get; } = new(ReadPlatformReferences());

    internal ImmutableArray<MetadataReference> References { get; private init; }

    internal LanguageVersion LanguageVersion { get; private init; } = LanguageVersion.Latest;

    internal CSharpCompilationOptions Options { get; private init; } =
        new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true);

    /// <summary>Creates a project with these references only.</summary>
    public static RoslynTestProject Referencing(params MetadataReference[] references)
    {
        return new RoslynTestProject([.. references]);
    }

    public RoslynTestProject WithLanguageVersion(LanguageVersion value)
    {
        return this with { LanguageVersion = value };
    }

    public RoslynTestProject WithNullable(NullableContextOptions value)
    {
        return WithCompilationOptions(options => options.WithNullableContextOptions(value));
    }

    public RoslynTestProject WithCompilationOptions(
        Func<CSharpCompilationOptions, CSharpCompilationOptions> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        return this with { Options = change(Options) };
    }

    public RoslynTestProject WithReference(MetadataReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        return this with { References = References.Add(reference) };
    }

    /// <summary>Adds a reference to an assembly unless the project already has it.</summary>
    public RoslynTestProject WithReference(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        var isReferenced = References
            .OfType<PortableExecutableReference>()
            .Any(reference => reference.FilePath == assembly.Location);
        return isReferenced
            ? this
            : WithReference(MetadataReference.CreateFromFile(assembly.Location));
    }

    /// <summary>
    /// Compiles source in this project into an in-memory assembly which tests can reference and
    /// execute through <c>ExpectOutput</c> or <c>ExpectSameOutput</c>.
    /// </summary>
    public MetadataReference CompileReference(string assemblyName, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);

        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion));
        var compilation = CSharpCompilation.Create(assemblyName, [tree], References, Options);
        return TestProgram.CreateReference(assemblyName, TestProgram.Emit(compilation));
    }

    private static ImmutableArray<MetadataReference> ReadPlatformReferences()
    {
        var paths = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")
            ?? throw new InvalidOperationException("The host doesn't list its platform assemblies.");
        return paths
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToImmutableArray();
    }
}
