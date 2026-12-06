using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SourceGeneration.Testing;

/// <summary>Compiles and runs test source.</summary>
internal static class TestProgram
{
    private static readonly TimeSpan DefaultExecutionTimeout = TimeSpan.FromSeconds(30);

    private static readonly ConditionalWeakTable<MetadataReference, CompiledAssembly> CompiledReferences = new();

    private static readonly ImmutableHashSet<string> NullabilityWarnings = CSharpCommandLineParser.Default
        .Parse(["-warnaserror+:nullable"], baseDirectory: null, sdkDirectory: null)
        .CompilationOptions
        .SpecificDiagnosticOptions
        .Keys
        .ToImmutableHashSet(StringComparer.Ordinal);

    /// <summary>The compiler errors and nullability warnings.</summary>
    public static ImmutableArray<Diagnostic> GetErrors(Compilation compilation)
    {
        return compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error || IsNullabilityWarning(diagnostic))
            .ToImmutableArray();
    }

    public static MetadataReference CreateReference(string assemblyName, ImmutableArray<byte> image)
    {
        var reference = MetadataReference.CreateFromImage(image);
        CompiledReferences.Add(reference, new CompiledAssembly(assemblyName, image));
        return reference;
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
    public static async Task<string> RunAsync(
        Compilation compilation,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var image = Emit(compilation).ToArray();
        var references = compilation.References.ToArray();
        var deadline = timeout ?? DefaultExecutionTimeout;
        var runTask = Task.Run(() => Invoke(image, references), cancellationToken);
        try
        {
            return await runTask.WaitAsync(deadline, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(
                $"Test program 'C.Run()' did not finish within {deadline.TotalSeconds:0.#} seconds.");
        }
    }

    private static string Invoke(byte[] image, MetadataReference[] references)
    {
        using var assembly = new MemoryStream(image);
        var context = new RunLoadContext(references);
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
        return !diagnostic.IsSuppressed
            && diagnostic.Severity == DiagnosticSeverity.Warning
            && NullabilityWarnings.Contains(diagnostic.Id);
    }

    private sealed record CompiledAssembly(string Name, ImmutableArray<byte> Image);

    private sealed class RunLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, ImmutableArray<byte>> inMemory = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> filePaths = [];

        public RunLoadContext(IEnumerable<MetadataReference> references)
            : base(isCollectible: true)
        {
            foreach (var reference in references)
            {
                if (CompiledReferences.TryGetValue(reference, out var compiled))
                {
                    inMemory[compiled.Name] = compiled.Image;
                }
                else if (reference is PortableExecutableReference { FilePath: { } path } && File.Exists(path))
                {
                    filePaths.Add(path);
                }
            }

            Resolving += ResolveExternalFile;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is { } name && inMemory.TryGetValue(name, out var image))
            {
                using var stream = new MemoryStream(image.ToArray());
                return LoadFromStream(stream);
            }

            return null;
        }

        private Assembly? ResolveExternalFile(AssemblyLoadContext context, AssemblyName assemblyName)
        {
            if (assemblyName.Name is null)
            {
                return null;
            }

            foreach (var path in filePaths)
            {
                if (MatchesAssemblyName(path, assemblyName.Name))
                {
                    return LoadFromAssemblyPath(path);
                }
            }

            return null;
        }

        private static bool MatchesAssemblyName(string path, string expectedName)
        {
            try
            {
                return string.Equals(
                    AssemblyName.GetAssemblyName(path).Name,
                    expectedName,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (BadImageFormatException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }
}
