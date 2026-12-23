using System;
using System.Linq;

namespace Agni.VisualStudio;

internal static class FileUri
{
    public static string Of(string path)
    {
        if (path.IndexOf('%') < 0 || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return new Uri(path).AbsoluteUri;
        }

        string[] parts = path.Split('\\');
        return "file:///" + parts[0] + "/" + string.Join("/", parts.Skip(1).Select(Uri.EscapeDataString));
    }
}
