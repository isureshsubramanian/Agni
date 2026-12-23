using Agni.Diagnostics;

namespace Agni.LanguageServer;

internal sealed record Position(int Line, int Character);

internal sealed record Range(Position Start, Position End);

internal sealed record Place(string Uri, Range Range);

internal static class Places
{
    public static Position At(SourceFile file, int offset)
    {
        int inside = Math.Clamp(offset, 0, file.Text.Length);
        int line = file.GetLine(inside);
        return new Position(line - 1, inside - file.GetLineSpan(line).Start);
    }

    public static Range Of(SourceFile file, TextSpan span) => new(At(file, span.Start), At(file, span.End));

    public static int Offset(SourceFile file, Position position)
    {
        if (position.Line < 0)
        {
            return 0;
        }

        if (position.Line >= file.LineCount)
        {
            return file.Text.Length;
        }

        TextSpan line = file.GetLineSpan(position.Line + 1);
        return line.Start + Math.Clamp(position.Character, 0, line.Length);
    }

    public static string? PathOf(string uri)
    {
        string plain = uri.Replace("%3A", ":", StringComparison.OrdinalIgnoreCase);
        try
        {
            return Uri.TryCreate(plain, UriKind.Absolute, out Uri? parsed) && parsed.IsFile ? Path.GetFullPath(parsed.LocalPath) : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    public static string UriOf(string path)
    {
        if (!path.Contains('%', StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return new Uri(path).AbsoluteUri;
        }

        string[] parts = path.Split(Path.DirectorySeparatorChar);
        string root = parts[0].Length == 0 ? string.Empty : "/" + parts[0];
        return "file://" + root + "/" + string.Join('/', parts.Skip(1).Select(Uri.EscapeDataString));
    }

    public static bool Same(string first, string second) =>
        string.Equals(first, second, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    public static StringComparer Paths => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
}
