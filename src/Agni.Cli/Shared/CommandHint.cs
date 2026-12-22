using Agni.Diagnostics;

namespace Agni.Cli;

internal static class CommandHint
{
    public static string Run(string command, string path, string options = "")
    {
        string shown = ShownPaths.Slashes(path);
        if (shown.All(static c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '-' or ':'))
        {
            return $"Run 'agni {command} {shown}{options}'";
        }

        string argument = OperatingSystem.IsWindows()
            ? "\"" + shown + "\""
            : "'" + shown.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        return $"Run agni {command} {argument}{options}";
    }
}
