using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;
using AgniWatch.Live;

namespace AgniWatch.Addresses;

public static class AddressFiles
{
    public const int MostAddresses = 1_001;
    private const int MostBytes = 16 * 1024 * 1024;
    private const string Name = "addresses.json";

    public static async Task<bool> WriteAsync(string logFolder, AddressList list, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(list);
        RemoveOld(logFolder);
        if (!IsWhole(list))
        {
            return false;
        }

        try
        {
            byte[] content = JsonSerializer.SerializeToUtf8Bytes(list, AddressListJson.Default.AddressList);
            if (content.Length > MostBytes)
            {
                return false;
            }

            LogFile.CheckReadable(logFolder);
            string folder = Path.Combine(logFolder, LiveFolder.Name);
            LogFile.MakeFolder(folder);
            string path = Path.Combine(folder, Name), next = path + ".next";
            File.Delete(next);
            FileStreamOptions options = new()
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous,
            };
            await using (FileStream file = LogFile.CreatePrivate(next, options))
            {
                await file.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            }

            File.Move(next, path, overwrite: true);
            return true;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            return false;
        }
    }

    public static async Task<(AddressList? List, string Problem)> ReadAsync(string logFolder, string? older, CancellationToken cancellationToken)
    {
        string which = older is null ? "The website's address list" : "The older address list";
        try
        {
            string path;
            if (older is null)
            {
                LogFile.CheckReadable(logFolder);
                path = Path.Combine(logFolder, LiveFolder.Name, Name);
            }
            else
            {
                path = Path.GetFullPath(older);
            }

            LogFile.CheckReadable(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "");
            FileInfo entry = new(path);
            if (entry.LinkTarget is not null)
            {
                return (null, $"{which} is a link. Use a private copy of the file.");
            }

            long length = entry.Length;
            if (length > MostBytes)
            {
                return (null, $"{which} is too large. Use an address list of at most 16 MB.");
            }

            if (length == 0)
            {
                return (null, $"{which} is empty or is not a regular file. Use a file written by the website.");
            }

            await using FileStream file = LogFile.OpenRead(path, FileOptions.Asynchronous);
            byte[] content = new byte[length];
            await file.ReadExactlyAsync(content, cancellationToken).ConfigureAwait(false);
            byte[] more = new byte[1];
            if (await file.ReadAsync(more, cancellationToken).ConfigureAwait(false) == 0)
            {
                if (TooMany(content))
                {
                    return (null, $"{which} has more than 1,001 addresses. Use a smaller website's list.");
                }

                AddressList? list = JsonSerializer.Deserialize(content, AddressListJson.Default.AddressList);
                if (list is not null && IsWhole(list))
                {
                    return (list, "");
                }
            }
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException or EndOfStreamException)
        {
            return (null, Damaged(which));
        }
        catch (Exception problem) when (problem is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, older is null
                ? $"{which} is missing. Start the website or choose its log folder with --log."
                : $"{which} is missing. Give --since a copy of the website's address list.");
        }
        catch (Exception problem) when (problem is LogProblemException or UnauthorizedAccessException or SecurityException)
        {
            return (null, $"{which} cannot be opened safely. Use a file and folder that only your account can open.");
        }
        catch (Exception problem) when (problem is IOException or ArgumentException or NotSupportedException)
        {
            return (null, $"{which} cannot be read. Check that the file is present and try again.");
        }

        return (null, Damaged(which));
    }

    private static void RemoveOld(string logFolder)
    {
        try
        {
            File.Delete(Path.Combine(logFolder, LiveFolder.Name, Name));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }

    private static string Damaged(string which) =>
        $"{which} is damaged or is not an address list. Use a file written by the website.";

    private static bool TooMany(ReadOnlySpan<byte> content)
    {
        Utf8JsonReader reader = new(content);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool addresses = reader.ValueTextEquals("addresses"u8);
            if (!reader.Read())
            {
                return false;
            }

            if (addresses && reader.TokenType == JsonTokenType.StartArray)
            {
                for (int count = 0; reader.Read() && reader.TokenType != JsonTokenType.EndArray; count++)
                {
                    if (count == MostAddresses)
                    {
                        return true;
                    }

                    reader.Skip();
                }
            }
            else
            {
                reader.Skip();
            }
        }

        return false;
    }

    private static bool IsWhole(AddressList list)
    {
        if (list.Port is < 1 or > 65_535 || string.IsNullOrWhiteSpace(list.Folder) || !Path.IsPathFullyQualified(list.Folder)
            || list.Addresses is not { Length: > 0 and <= MostAddresses })
        {
            return false;
        }

        HashSet<(string Method, string Path)> seen = [];
        return list.Addresses.All(address => IsAddress(address) && seen.Add((address.Method, address.Path)));
    }

    private static bool IsAddress(ListedAddress? address) =>
        address is { Method: "GET" or "POST" or "PUT" or "PATCH" or "DELETE", MostBytes: >= 0 and <= 10_485_760 }
        && address.Path is ['/', ..] && address.Path.All(static letter => char.IsAsciiLetterLower(letter) || char.IsAsciiDigit(letter) || letter is '/' or '-' or '_')
        && (address.Path == "/" || !address.Path.EndsWith('/') && !address.Path.Contains("//", StringComparison.Ordinal))
        && !string.IsNullOrWhiteSpace(address.Access) && address.Access.Length <= 100 && address.Access.Trim().Length == address.Access.Length
        && !address.Access.EnumerateRunes().Any(static letter => Rune.GetUnicodeCategory(letter) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
        && AreFields(address.Takes) && AreFields(address.Gives)
        && (address.Takes.Count == 0 || address.Method != "GET" && address.MostBytes > 0);

    private static bool AreFields(IReadOnlyList<ListedField>? fields)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        return fields is not null && fields.All(field =>
            field is { Name.Length: > 0 and <= 100, Kind: ListedField.TextKind or ListedField.NumberKind or ListedField.YesNoKind }
            && char.IsAsciiLetter(field.Name[0]) && field.Name.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_')
            && field.Least <= field.Most && (field.Kind != ListedField.TextKind || field.Least >= 0) && names.Add(field.Name));
    }
}
