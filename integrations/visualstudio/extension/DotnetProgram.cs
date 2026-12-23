using System;
using System.IO;
using System.Linq;

namespace Agni.VisualStudio;

internal static class DotnetProgram
{
    private const string FileName = "dotnet.exe";

    public static string Choose(string chosen, string? searchPath, string programFiles, Func<string, bool> exists)
    {
        if (chosen.Length > 0)
        {
            return chosen;
        }

        char[] unusable = Path.GetInvalidPathChars();
        return (searchPath ?? string.Empty).Split(';')
            .Select(folder => folder.Trim().Trim('"'))
            .Where(folder => folder.Length > 0 && folder.IndexOfAny(unusable) < 0 && Path.IsPathRooted(folder))
            .Append(Path.Combine(programFiles, "dotnet"))
            .Select(folder => Path.Combine(folder, FileName))
            .FirstOrDefault(exists) ?? FileName;
    }
}
