using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace SourceGeneration.Testing;

/// <summary>Compiles and runs test source.</summary>
internal static class TestProgram
{
    /// <summary>The compiler errors and nullability warnings.</summary>
    public static ImmutableArray<Diagnostic> GetErrors(Compilation compilation)
    {
        return compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error || IsNullabilityWarning(diagnostic))
            .ToImmutableArray();
    }

    public static ImmutableArray<byte> Emit(Compilation compilation)
    {
        using var assembly = new MemoryStream();
        var emitted = compilation.Emit(assembly);
        if (!emitted.Success)
        {
            throw new InvalidOperationException(
                "The test source doesn't compile:" + Environment.NewLine
                + string.Join(Environment.NewLine, emitted.Diagnostics));
        }

        return [.. assembly.ToArray()];
    }

    /// <summary>Invokes <c>public static string C.Run()</c>.</summary>
    public static string Run(Compilation compilation)
    {
        using var assembly = new MemoryStream(Emit(compilation).ToArray());
        var context = new AssemblyLoadContext(name: null, isCollectible: true);
        try
        {
            var run = context.LoadFromStream(assembly)
                .GetType("C")?
                .GetMethod("Run", BindingFlags.Static | BindingFlags.Public, Type.EmptyTypes);
            if (run?.ReturnType != typeof(string))
            {
                throw new InvalidOperationException(
                    "Declare 'public static string Run()' in a class 'C' to compare outputs.");
            }

            return (string)run.Invoke(obj: null, parameters: null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static bool IsNullabilityWarning(Diagnostic diagnostic)
    {
        return !diagnostic.IsSuppressed && diagnostic.Id.StartsWith("CS86", StringComparison.Ordinal);
    }
}
