using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SourceGeneration.Testing;

/// <summary>The project that consumes the tested package. Instances are immutable.</summary>
public sealed record ConsumerProject
{
    private ConsumerProject()
    {
    }

    /// <summary>
    /// Targets the .NET version that runs the test, with nullable references and the default language
    /// version.
    /// </summary>
    public static ConsumerProject Default { get; } = new();

    internal string TargetFramework { get; private init; } =
        FormattableString.Invariant($"net{Environment.Version.Major}.0");

    internal LanguageVersion LanguageVersion { get; private init; } = LanguageVersion.Default;

    internal NullableContextOptions Nullable { get; private init; } = NullableContextOptions.Enable;

    public ConsumerProject WithTargetFramework(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        return this with { TargetFramework = value };
    }

    public ConsumerProject WithLanguageVersion(LanguageVersion value)
    {
        return this with { LanguageVersion = value };
    }

    public ConsumerProject WithNullable(NullableContextOptions value)
    {
        return this with { Nullable = value };
    }
}
