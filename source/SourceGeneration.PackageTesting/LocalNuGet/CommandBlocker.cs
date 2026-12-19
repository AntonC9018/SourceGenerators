using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SourceGeneration.Testing.LocalNuGet;

/// <summary>Makes commands unavailable to a consumer by changing its PATH.</summary>
internal static class CommandBlocker
{
    private static readonly string[] WindowsExtensions = [".exe", ".cmd", ".bat", ".com"];

    public static string CreatePath(
        string currentPath,
        IReadOnlyCollection<string> commands,
        string stubDirectory)
    {
        // A stub would not hide an .exe: Windows looks for that extension first when a program
        // starts another one without a shell.
        return OperatingSystem.IsWindows()
            ? RemoveDirectoriesWithCommands(currentPath, commands)
            : PrependStubs(currentPath, commands, stubDirectory);
    }

    private static string RemoveDirectoriesWithCommands(
        string currentPath,
        IReadOnlyCollection<string> commands)
    {
        var directories = currentPath
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(directory => !commands.Any(command => ContainsWindowsCommand(directory, command)));
        return string.Join(Path.PathSeparator, directories);
    }

    private static bool ContainsWindowsCommand(string directory, string command)
    {
        var path = Path.Combine(directory, command);
        return WindowsExtensions.Contains(Path.GetExtension(command), StringComparer.OrdinalIgnoreCase)
            ? File.Exists(path)
            : WindowsExtensions.Any(extension => File.Exists(path + extension));
    }

    private static string PrependStubs(
        string currentPath,
        IReadOnlyCollection<string> commands,
        string stubDirectory)
    {
        Directory.CreateDirectory(stubDirectory);
        foreach (var command in commands)
        {
            var path = Path.Combine(stubDirectory, command);
            File.WriteAllText(
                path,
                $"#!/bin/sh\necho 'A package consumer must not run {command}.' >&2\nexit 99\n");
#pragma warning disable CA1416 // Only called outside Windows.
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#pragma warning restore CA1416
        }

        return stubDirectory + Path.PathSeparator + currentPath;
    }
}
