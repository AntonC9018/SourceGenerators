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

    internal NullableContextOptions Nullable { get; private init; } = NullableContextOptions.Disable;

    public RoslynTestProject WithLanguageVersion(LanguageVersion value)
    {
        return this with { LanguageVersion = value };
    }

    public RoslynTestProject WithNullable(NullableContextOptions value)
    {
        return this with { Nullable = value };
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
            : this with { References = References.Add(MetadataReference.CreateFromFile(assembly.Location)) };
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
