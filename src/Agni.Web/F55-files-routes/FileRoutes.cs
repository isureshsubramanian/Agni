using System.Collections.Concurrent;
using Agni.Runtime;

namespace Agni.Web;

public static class FileRoutes
{
    public const long MostKeptBytes = 10_000_000;

    private const int KeptNameLength = 32;

    private static readonly ConcurrentDictionary<long, KeptUpload> s_uploads = new();
    private static readonly ConcurrentDictionary<string, long> s_numbers = new(StringComparer.Ordinal);
    private static long s_next;
    private static Files? s_files;

    public static bool IsOpen => Volatile.Read(ref s_files) is not null;

    public static void Use(string? folder)
    {
        Volatile.Write(ref s_files, folder is null ? null : new Files(folder, MostKeptBytes));
    }

    public static async Task<string> KeepAsync(long upload, AgniList<string> kinds, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ContainedWork.Continue();
        if (FileAccessChecks.Refusal() is { } refusal)
        {
            ProgramStop.Stop(StopKind.WebCallRefused, location, refusal);
        }

        Files? files = Volatile.Read(ref s_files);
        if (files is null || !s_uploads.TryGetValue(upload, out KeptUpload? given))
        {
            return FileAccessChecks.Answer(FileAccessChecks.NotStored, string.Empty);
        }

        string[] wanted = WebAddressParts.Items(kinds);
        CancellationToken stop = ContainedWork.Token;
        try
        {
            StoredUpload stored;
            var content = new FileStream(given.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (content.ConfigureAwait(false))
            {
                stored = await ContainedWork.Until(files.KeepAsync(content, given.ShownName, MostKeptBytes, content.Length, stop)).ConfigureAwait(false);
            }

            ContainedWork.Continue();
            if (!wanted.Contains(KindOf(stored.Name), StringComparer.Ordinal))
            {
                files.Remove(stored.Name);
                return FileAccessChecks.Answer(FileAccessChecks.WrongKind, string.Empty);
            }

            return FileAccessChecks.Answer(FileAccessChecks.Kept, stored.Name);
        }
        catch (UploadRefusedException refused)
        {
            ContainedWork.Continue();
            return FileAccessChecks.Answer(refused.Failure == UploadFailure.TooLarge ? FileAccessChecks.TooLarge : FileAccessChecks.WrongKind, string.Empty);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            ContainedWork.Continue();
            return FileAccessChecks.Answer(FileAccessChecks.NotStored, string.Empty);
        }
    }

    public static void Remove(string file, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(file);
        ContainedWork.Continue();
        if (PretendedSites.Now is not null)
        {
            return;
        }

        if (FileAccessChecks.Refusal() is { } refusal)
        {
            ProgramStop.Stop(StopKind.WebCallRefused, location, refusal);
        }

        if (Volatile.Read(ref s_files) is { } files && IsKeptName(file))
        {
            files.Remove(file);
        }
    }

    public static bool IsKeptName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot == KeptNameLength && name[..dot].All(char.IsAsciiHexDigitUpper) && name[dot..] is ".jpg" or ".png";
    }

    internal static FileStream? OpenKept(string name) =>
        IsKeptName(name) && Volatile.Read(ref s_files) is { } files ? files.Open(name) : null;

    internal static long Register(string path, string shownName)
    {
        long number = Interlocked.Increment(ref s_next);
        s_uploads[number] = new KeptUpload(path, shownName);
        s_numbers[path] = number;
        return number;
    }

    internal static void Forget(string path)
    {
        if (s_numbers.TryRemove(path, out long number))
        {
            s_uploads.TryRemove(number, out _);
        }
    }

    internal static int Waiting => s_uploads.Count;

    private static string KindOf(string name) => name.EndsWith(".png", StringComparison.Ordinal) ? "Png" : "Jpeg";

    private sealed record KeptUpload(string Path, string ShownName);
}
