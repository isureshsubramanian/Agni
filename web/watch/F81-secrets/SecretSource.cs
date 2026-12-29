using System.Collections;
using System.Security.Cryptography;
using System.Text;

namespace AgniWatch;

internal static class SecretSource
{
    internal const string Prefix = "AGNI_SECRET_";
    internal const int MostValueBytes = 4096;
    internal const int MostFileBytes = 64 * 1024;
    private const string FileName = "web.secrets";
    private const string Damaged = "web.secrets is damaged. Use UTF-8 and put one secret name and value on each line.";
    private const string Links = "web.secrets and its start folder must not have links. Use an ordinary file in the start folder.";
    private const string Rights = "The permissions on web.secrets or its start folder are unsafe. Restrict access to your account as for the security log.";

    public static Dictionary<string, SecretValue> TakeEnvironment()
    {
        Dictionary<string, SecretValue> result = new(StringComparer.Ordinal);
        List<KeyValuePair<string, string>> found = [];
        try
        {
            foreach (DictionaryEntry item in Environment.GetEnvironmentVariables(EnvironmentVariableTarget.Process))
            {
                if (item.Key is string key && key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(new(key, (string?)item.Value ?? ""));
                    Environment.SetEnvironmentVariable(key, null, EnvironmentVariableTarget.Process);
                }
            }
        }
        catch (Exception problem) when (problem is ArgumentException or InvalidOperationException or System.Security.SecurityException)
        {
            throw new SecretProblem("Secret environment variables could not be removed. Check how the website starts before running it again.");
        }

        foreach ((string name, string value) in found)
        {
            if (!IsVariable(name) || !IsValue(value))
            {
                throw new SecretProblem("A secret environment variable is damaged. Check the name and value in the startup settings.");
            }

            Add(result, name, value);
        }

        return result;
    }

    public static async Task AddFileAsync(string folder, Dictionary<string, SecretValue> values, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            string path = Path.Combine(full, FileName);
            if (Attributes(path) is not { } attributes)
            {
                return;
            }

            if (IsLink(attributes) || IsLink(File.GetAttributes(full)))
            {
                throw new SecretProblem(Links);
            }

            if ((attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
            {
                throw new SecretProblem("web.secrets is not an ordinary file. Replace it with a private file.");
            }

            LogFile.CheckReadable(full);
            await SecretGit.CheckAsync(full, FileName, clock, cancellationToken).ConfigureAwait(false);
            await using FileStream file = SecretFileHandle.Open(path);
            if (!file.CanSeek)
            {
                throw new SecretProblem("web.secrets is not an ordinary file. Replace it with a private file.");
            }

            if (IsLink(File.GetAttributes(path)) || IsLink(File.GetAttributes(full)))
            {
                throw new SecretProblem(Links);
            }

            byte[] bytes = new byte[MostFileBytes + 1];
            try
            {
                int count = await file.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
                if (count > MostFileBytes)
                {
                    throw new SecretProblem("web.secrets is too large. Keep it at or below 65,536 bytes.");
                }

                Read(bytes.AsSpan(0, count), values);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        catch (LogProblemException)
        {
            throw new SecretProblem(Rights);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or EntryPointNotFoundException or DllNotFoundException)
        {
            throw new SecretProblem("web.secrets could not be read. Check the start folder and the file's permissions.");
        }
    }

    internal static FileAttributes? Attributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    internal static bool IsLink(FileAttributes attributes) => (attributes & FileAttributes.ReparsePoint) != 0;

    internal static bool IsValue(string value)
    {
        if (value is not { Length: > 0 and <= MostValueBytes } || value.Any(char.IsControl))
        {
            return false;
        }

        try
        {
            return SecretEntry.Utf8.GetByteCount(value) <= MostValueBytes;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    internal static bool IsName(ReadOnlySpan<char> name)
    {
        if (name.Length is < 1 or > 64 || !char.IsAsciiLetterUpper(name[0]) || name[^1] == '_')
        {
            return false;
        }

        bool underscore = false;
        foreach (char c in name)
        {
            if (!(char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || (c == '_' && !underscore)))
            {
                return false;
            }

            underscore = c == '_';
        }

        return true;
    }

    private static bool IsVariable(string variable)
    {
        if (!variable.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        ReadOnlySpan<char> name = variable.AsSpan(Prefix.Length);
        int suffix = name.IndexOf("__", StringComparison.Ordinal);
        return suffix < 0 ? IsName(name) : IsName(name[..suffix]) && name[suffix..] is "__OLD" or "__SINCE" or "__DAYS";
    }

    private static void Read(ReadOnlySpan<byte> bytes, Dictionary<string, SecretValue> values)
    {
        string content;
        try
        {
            content = SecretEntry.Utf8.GetString(bytes.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new SecretProblem(Damaged);
        }

        using StringReader reader = new(content);
        bool any = false;
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                throw new SecretProblem(Damaged);
            }

            string name = line[..equals];
            string value = line[(equals + 1)..];
            if (!IsVariable(name) || !IsValue(value))
            {
                throw new SecretProblem(Damaged);
            }

            Add(values, name, value);
            any = true;
        }

        if (!any)
        {
            throw new SecretProblem(Damaged);
        }
    }

    private static void Add(Dictionary<string, SecretValue> values, string name, string value)
    {
        if (!values.TryAdd(name, new(value)))
        {
            throw new SecretProblem($"The secret setting {name[Prefix.Length..]} appears more than once. Keep one copy.");
        }
    }
}
