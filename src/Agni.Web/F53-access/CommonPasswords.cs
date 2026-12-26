using System.Collections.Frozen;
using System.IO.Compression;

namespace Agni.Web.Access;

internal static class CommonPasswords
{
    private const string ListName = "common-passwords.txt.gz";

    private static readonly Lazy<FrozenSet<string>> s_words = new(Read);

    internal static int Count => s_words.Value.Count;

    internal static bool Contains(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return s_words.Value.Contains(password);
    }

    private static FrozenSet<string> Read()
    {
        using Stream packed = typeof(CommonPasswords).Assembly.GetManifestResourceStream(ListName)
            ?? throw new InvalidOperationException("The list of common passwords is missing.");
        using var unpacked = new GZipStream(packed, CompressionMode.Decompress);
        using var reader = new StreamReader(unpacked);
        var words = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && line[0] != '#')
            {
                words.Add(line);
            }
        }

        return words.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}
