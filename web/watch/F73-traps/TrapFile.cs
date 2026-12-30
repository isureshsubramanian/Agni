using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWatch;

internal sealed record TrapEntry(string Name, DateTimeOffset Created, string Fingerprint);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false,
    WriteIndented = true)]
[JsonSerializable(typeof(TrapEntry[]))]
internal sealed partial class TrapJson : JsonSerializerContext;

internal static class TrapFile
{
    public const string FileName = "web.traps";
    public const int MostTraps = 100;
    private const int MostBytes = 64 * 1024;
    private const int LongestName = 100;
    private const int FingerprintHexLength = 64;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static (IReadOnlyList<TrapEntry> Traps, string? Problem) Read(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string path = Path.Combine(folder, FileName);
        if (Directory.Exists(path))
        {
            return ([], $"{FileName} is a folder, not a file. Move or remove it.");
        }

        byte[] buffer = new byte[MostBytes + 1];
        int count;
        try
        {
            using FileStream stream = LogFile.OpenRead(path);
            count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (FileNotFoundException)
        {
            return ([], null);
        }
        catch (DirectoryNotFoundException)
        {
            return ([], null);
        }
        catch (LogProblemException problem)
        {
            return ([], problem.Message);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return ([], $"{FileName} cannot be read. Check its rights or remove it, or manage traps with agniweb trap.");
        }

        if (count == buffer.Length)
        {
            return ([], string.Create(CultureInfo.InvariantCulture, $"{FileName} is too large. It may contain at most {MostBytes} bytes."));
        }

        if (count == 0)
        {
            return ([], $"{FileName} is damaged: it is empty. Remove it or create traps again with agniweb trap.");
        }

        TrapEntry[]? entries;
        try
        {
            ReadOnlySpan<byte> bytes = buffer.AsSpan(0, count);
            string text = Utf8.GetString(bytes.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes);
            entries = JsonSerializer.Deserialize(text, TrapJson.Default.TrapEntryArray);
        }
        catch (Exception problem) when (problem is DecoderFallbackException or JsonException)
        {
            return ([], $"{FileName} is damaged. Fix or remove it, or manage traps with agniweb trap.");
        }

        if (entries is null)
        {
            return ([], $"{FileName} is damaged. Fix or remove it, or manage traps with agniweb trap.");
        }

        if (entries.Length > MostTraps)
        {
            return ([], string.Create(CultureInfo.InvariantCulture, $"{FileName} has more than {MostTraps} traps, which is the most allowed. Remove some with agniweb trap remove."));
        }

        return Validate(entries);
    }

    public static (FileStream? Only, string Problem) Lock(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        try
        {
            return (new FileStream(Path.Combine(folder, FileName + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1), "");
        }
        catch (UnauthorizedAccessException)
        {
            return (null, "this account may not write in this folder.");
        }
        catch (IOException)
        {
            return (null, "another agniweb trap command is running here. Try again in a moment.");
        }
    }

    public static void Write(string folder, IReadOnlyList<TrapEntry> traps)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(traps);
        string path = Path.Combine(folder, FileName);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new LogProblemException("The files and folders of the security log and the live view must not be links.");
        }

        if (Directory.Exists(path))
        {
            throw new IOException($"{FileName} is a folder, not a file.");
        }

        byte[] content = JsonSerializer.SerializeToUtf8Bytes([.. traps], TrapJson.Default.TrapEntryArray);
        string next = path + ".next";
        File.Delete(next);
        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        using (FileStream file = LogFile.CreatePrivate(next, options))
        {
            file.Write(content);
        }

        File.Move(next, path, overwrite: true);
    }

    public static string? NameProblem(string name) => name switch
    {
        _ when string.IsNullOrWhiteSpace(name) => "is empty",
        _ when name.Length > LongestName => "is too long",
        _ when name.Contains('?', StringComparison.Ordinal) => "has a question mark",
        _ when name.EnumerateRunes().Any(IsUnseen) || name.Trim().Length != name.Length => "has spaces at its ends or letters that cannot be seen",
        _ => null,
    };

    private static (IReadOnlyList<TrapEntry> Traps, string? Problem) Validate(TrapEntry[] entries)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> fingerprints = new(StringComparer.Ordinal);
        foreach (TrapEntry entry in entries)
        {
            if (entry is null)
            {
                return ([], $"{FileName} is damaged: an entry is empty.");
            }

            if (NameProblem(entry.Name.Replace('?', '.')) is { } wrongName)
            {
                return ([], $"{FileName} is damaged: a trap name {wrongName}.");
            }

            if (!names.Add(entry.Name))
            {
                return ([], $"{FileName} is damaged: a trap name appears more than once.");
            }

            if (entry.Created == default)
            {
                return ([], $"{FileName} is damaged: a trap has no valid date.");
            }

            if (!IsFingerprint(entry.Fingerprint))
            {
                return ([], $"{FileName} is damaged: a trap fingerprint is invalid.");
            }

            if (!fingerprints.Add(entry.Fingerprint))
            {
                return ([], $"{FileName} is damaged: two traps share a fingerprint.");
            }
        }

        return (entries, null);
    }

    private static bool IsFingerprint(string fingerprint) =>
        fingerprint.Length == FingerprintHexLength && fingerprint.All(char.IsAsciiHexDigitUpper);

    private static bool IsUnseen(Rune letter) =>
        Rune.GetUnicodeCategory(letter) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        || letter.Value is 0x034F or 0x115F or 0x1160 or 0x2800 or 0x3164 or 0xFFA0 or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0000 and <= 0xE0FFF);
}
