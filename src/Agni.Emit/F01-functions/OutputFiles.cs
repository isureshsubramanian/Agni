using System.Security.Cryptography;
using Agni.Diagnostics;

namespace Agni.Emit;

internal sealed class RuntimeAssetReadException(string path, Exception innerException)
    : IOException($"Could not read runtime asset '{path}'. {innerException.Message.ReplaceLineEndings(" ")}", innerException);

internal static class OutputFiles
{
    private const string StagingPrefix = ".agni-new-";
    private const string Pending = ".pending";
    private const string Previous = "previous";
    private const string Written = "written";
    private const string Deleted = "deleted";

    public static string Stage(string outputFolder) => Guard(outputFolder, () =>
    {
        Directory.CreateDirectory(outputFolder);
        foreach (string staging in Directory.EnumerateDirectories(outputFolder, StagingPrefix + "*"))
        {
            if (Guid.TryParseExact(Path.GetFileName(staging)[StagingPrefix.Length..], "N", out _))
            {
                Restore(staging, outputFolder);
                Remove(staging);
            }
        }

        return Directory.CreateDirectory(Path.Combine(outputFolder, StagingPrefix + Guid.NewGuid().ToString("N"))).FullName;
    });

    public static async Task<T> WriteAsync<T>(string target, Func<CancellationToken, Task<T>> write, CancellationToken cancellationToken)
    {
        try
        {
            return await write(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is (IOException and not RuntimeAssetReadException) or UnauthorizedAccessException)
        {
            throw FileWriteException.From(target, exception);
        }
    }

    public static async Task CopyRuntimeAsync(string sourcePath, string targetPath, CancellationToken cancellationToken)
    {
        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(targetPath), StringComparison.Ordinal))
        {
            return;
        }

        await using FileStream source = OpenRuntimeAsset(sourcePath);
        await WriteAsync(targetPath, async token =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(targetPath))!);
            var target = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await using (target.ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                int size;
                while ((size = await ReadAsync(source, sourcePath, buffer, token).ConfigureAwait(false)) != 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
                }
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public static void Commit(string staging, string outputFolder, string? remove = null)
    {
        string[] staged = Guard(outputFolder, () =>
            Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(staging, path)).Order(StringComparer.Ordinal).ToArray());
        if (remove is not null && File.Exists(Path.Combine(outputFolder, remove)))
        {
            staged = [.. staged, remove];
        }
        string journal = Path.Combine(staging, ".prepare");
        string pending = Path.Combine(staging, Pending);
        string current = outputFolder;
        try
        {
            foreach (string name in staged)
            {
                current = Path.Combine(outputFolder, name);
                if (Directory.Exists(current))
                {
                    throw new IOException("a directory occupies the output file's path");
                }

                string entry = Path.Combine(journal, name);
                Directory.CreateDirectory(entry);
                if (string.Equals(name, remove, StringComparison.Ordinal))
                {
                    File.WriteAllText(Path.Combine(entry, Deleted), string.Empty);
                }
                else
                {
                    File.WriteAllText(Path.Combine(entry, Written), Fingerprint(Path.Combine(staging, name)));
                }
            }

            Directory.Move(journal, pending);
            foreach (string name in staged)
            {
                current = Path.Combine(outputFolder, name);
                if (File.Exists(current))
                {
                    File.Move(current, Path.Combine(pending, name, Previous));
                }

                if (!string.Equals(name, remove, StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(current)!);
                    File.Move(Path.Combine(staging, name), current);
                }
            }

            Directory.Move(pending, Path.Combine(staging, ".committed"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Restore(staging, outputFolder);
            throw FileWriteException.From(current, exception);
        }
    }

    public static void Remove(string staging)
    {
        try
        {
            if (Directory.Exists(staging) && !Directory.Exists(Path.Combine(staging, Pending))
                && !Directory.Exists(Path.Combine(staging, ".old")))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = exception;
        }
    }

    private static void Restore(string staging, string outputFolder)
    {
        string pending = Path.Combine(staging, Pending);
        if (Directory.Exists(Path.Combine(staging, ".old")))
        {
            throw new FileWriteException(staging, "a previous build left backups in .old. Stop programs using the output, move the entire recovery folder outside the output folder, and recover any needed files from its .old folder before building again");
        }

        if (!Directory.Exists(pending))
        {
            return;
        }

        string current = pending;
        try
        {
            IEnumerable<string> records = Directory.EnumerateFiles(pending, Written, SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(pending, Deleted, SearchOption.AllDirectories));
            foreach (string record in records)
            {
                string entry = Path.GetDirectoryName(record)!;
                string name = Path.GetRelativePath(pending, entry);
                string next = Path.Combine(staging, name);
                string output = Path.Combine(outputFolder, name);
                current = output;
                string previous = Path.Combine(entry, Previous);
                if (string.Equals(Path.GetFileName(record), Written, StringComparison.Ordinal) && !File.Exists(next))
                {
                    try
                    {
                        if (File.Exists(output) && !WrittenByAgni(entry, output))
                        {
                            throw new IOException("Another program wrote this file after the interrupted build, so Agni left it as it is. Move it out of the output folder or delete it, then build again");
                        }

                        File.Move(output, next);
                    }
                    catch (FileNotFoundException) when (!Directory.Exists(output))
                    {
                        File.Create(next).Dispose();
                    }
                }

                if (File.Exists(previous))
                {
                    File.Move(previous, output);
                }
            }

            current = pending;
            Directory.Move(pending, Path.Combine(staging, ".restored"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new FileWriteException(staging, $"the previous build could not be restored at '{current}'. The recovery folder was kept. Stop programs using the output, make the output and recovery folders writable, and move any conflicting output file or folder outside the output folder before retrying. "
                + FileWriteException.Reason(exception), exception);
        }
    }

    private static bool WrittenByAgni(string entry, string output)
    {
        string record = Path.Combine(entry, Written);
        return File.Exists(record)
            && string.Equals(File.ReadAllText(record), Fingerprint(output), StringComparison.Ordinal);
    }

    private static string Fingerprint(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return stream.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static FileStream OpenRuntimeAsset(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new RuntimeAssetReadException(path, exception);
        }
    }

    private static async Task<int> ReadAsync(FileStream source, string path, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new RuntimeAssetReadException(path, exception);
        }
    }

    private static T Guard<T>(string target, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw FileWriteException.From(target, exception);
        }
    }
}
