using System.Text;
using Agni.Diagnostics;

namespace Agni.Cli;

internal static class CommandHint
{
    public static string Run(string command, string path, string options = "") =>
        "Run " + Quoted(command, path, options);

    public static string Quoted(string command, string path, string options = "") =>
        $"'{Bare(command, path, options)}'";

    public static string Bare(string command, string path, string options = "") =>
        $"agni {command} {Argument(path)}{options}";

    public static string Argument(string path)
    {
        string shown = ShownPaths.Slashes(path);
        if (shown.Length > 0 && shown.All(static c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '_' or '-' or ':'))
        {
            return shown;
        }

        if (OperatingSystem.IsWindows())
        {
            return "\"" + shown + "\"";
        }

        var text = new StringBuilder("\"");
        foreach (char c in shown)
        {
            if (c is '"' or '\\' or '$' or '`')
            {
                text.Append('\\');
            }

            text.Append(c);
        }

        return text.Append('"').ToString();
    }
}
