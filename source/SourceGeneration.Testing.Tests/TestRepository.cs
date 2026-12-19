using System;
using System.IO;
using System.Threading.Tasks;
using CliWrap;

namespace SourceGeneration.Testing.Tests;

/// <summary>A temporary repository with a package project and consumers of the package.</summary>
internal sealed class TestRepository : IDisposable
{
    public const string PackageId = "Probe.Library";
    public const string ProjectPath = "Library/Library.csproj";
    public const string PackageDirectory = "prebuilt";

    private TestRepository(string root)
    {
        Root = root;
    }

    public string Root { get; }

    public static TestRepository Create()
    {
        var repository = new TestRepository(
            Directory.CreateTempSubdirectory("package-testing-").FullName);
        repository.Write(
            "Library/Library.cs",
            "namespace Probe; public static class Library { public static string Name => \"probe\"; }");
        repository.Write("Library/README.md", "# Probe");
        repository.SetPackageVersion("1.0.0");
        return repository;
    }

    public void SetPackageVersion(string version)
    {
        Write(
            ProjectPath,
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <PackageId>{PackageId}</PackageId>
                <Version>{version}</Version>
                <PackageLicenseExpression>MIT</PackageLicenseExpression>
                <PackageReadmeFile>README.md</PackageReadmeFile>
              </PropertyGroup>
              <ItemGroup>
                <None Include="README.md" Pack="true" PackagePath="" />
              </ItemGroup>
            </Project>
            """);
    }

    public void WriteConsumer(string directory, string program, string packageReferences = "")
    {
        Write(
            $"{directory}/Consumer.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="{PackageId}" Version="0.0.0" />
                {packageReferences}
              </ItemGroup>
            </Project>
            """);
        Write($"{directory}/Program.cs", program);
    }

    public async Task PackAsync()
    {
        await Cli.Wrap("dotnet")
            .WithArguments(["pack", ProjectPath, "--output", PackageDirectory])
            .WithWorkingDirectory(Root)
            .ExecuteAsync();
    }

    public void Dispose()
    {
        Directory.Delete(Root, recursive: true);
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
