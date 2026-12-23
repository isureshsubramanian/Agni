using System;
using System.Diagnostics;
using System.IO;

namespace Agni.VisualStudio;

internal static class ConsoleRun
{
    public static ProcessStartInfo Start(string dotnet, string agni, string command, string file, bool pause)
    {
        string folder = Path.GetDirectoryName(file)!;
        bool shared = folder.StartsWith(@"\\", StringComparison.Ordinal);
        string line = (shared ? "pushd \"%AGNI_FOLDER%\" & " : string.Empty) + "\"%AGNI_DOTNET%\" \"%AGNI_PROGRAM%\" " + command + " \"%AGNI_FILE%\"" + (shared ? " & popd" : string.Empty) + (pause ? " & echo. & pause" : string.Empty);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /v:off /s /c \"" + line + "\"")
        {
            WorkingDirectory = shared ? Environment.SystemDirectory : folder,
            UseShellExecute = false,
        };
        start.EnvironmentVariables["AGNI_DOTNET"] = dotnet;
        start.EnvironmentVariables["AGNI_PROGRAM"] = agni;
        start.EnvironmentVariables["AGNI_FOLDER"] = folder;
        start.EnvironmentVariables["AGNI_FILE"] = Path.GetFileName(file);
        start.EnvironmentVariables["DOTNET_NOLOGO"] = "1";
        return start;
    }
}
