using System;
using System.IO;

namespace AiDevHelpers.IdeHelpers.Core;

/// <summary>
/// Decides whether a running instance holds a solution. A Visual Studio instance reports its .sln path; a VS Code
/// instance can report its workspace folder instead, which holds the solution when the solution sits directly in it.
/// </summary>
public static class SolutionMatch
{
    /// <summary>True when <paramref name="instanceSolutionPath"/> is the solution, or is a folder that directly holds it.</summary>
    public static bool Matches(string? instanceSolutionPath, string solutionPath)
    {
        if (string.IsNullOrWhiteSpace(instanceSolutionPath) || string.IsNullOrWhiteSpace(solutionPath))
        {
            return false;
        }

        if (PathCompare.Same(instanceSolutionPath, solutionPath))
        {
            return true;
        }

        try
        {
            var folder = Path.GetFullPath(instanceSolutionPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!Directory.Exists(folder))
            {
                return false;
            }

            var solutionFolder = Path.GetDirectoryName(Path.GetFullPath(solutionPath));
            return solutionFolder is not null
                && string.Equals(solutionFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), folder, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return false;
        }
    }
}
