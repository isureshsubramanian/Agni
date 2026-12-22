using System.Diagnostics;
using Agni.Diagnostics;

namespace Agni.Emit;

public static class RuntimeVersionCheck
{
    public static string? MixedVersionProblem(string outputFolder, string runtimeLibraryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeLibraryPath);
        string existing = Path.Combine(outputFolder, AgniCompiler.RuntimeLibraryName);
        if (!File.Exists(existing)
            || string.Equals(Path.GetFullPath(existing), Path.GetFullPath(runtimeLibraryPath), StringComparison.Ordinal))
        {
            return null;
        }

        string? found = ProductVersion(existing);
        string? used = ProductVersion(runtimeLibraryPath);
        if (found is null || used is null || string.Equals(found, used, StringComparison.Ordinal))
        {
            return null;
        }

        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputFolder));
        return DiagnosticCodes.RuntimeVersionMixed.Code + ": The output folder '" + folder + "' already holds " + AgniCompiler.RuntimeLibraryName
            + " from Agni " + found + ", but this build uses Agni " + used + ", so nothing was written. Programs and libraries built by different Agni versions "
            + "cannot share one folder. Rebuild everything in that folder with one Agni version, or build into a separate output folder.";
    }

    public static string? ProductVersion(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FileVersionInfo info;
        try
        {
            info = FileVersionInfo.GetVersionInfo(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException)
        {
            return null;
        }

        string? version = string.IsNullOrWhiteSpace(info.ProductVersion) ? info.FileVersion : info.ProductVersion;
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        int metadata = version.IndexOf('+', StringComparison.Ordinal);
        return (metadata < 0 ? version : version[..metadata]).Trim();
    }
}
