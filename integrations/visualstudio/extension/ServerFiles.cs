using System.IO;

namespace Agni.VisualStudio;

internal static class ServerFiles
{
    private static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(ServerFiles).Assembly.Location)!, "Server");

    public static string LanguageServer { get; } = Path.Combine(Folder, "agni-language-server.dll");

    public static string Agni { get; } = Path.Combine(Folder, "agni.dll");
}
