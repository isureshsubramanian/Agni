using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Agni.Diagnostics;

namespace Agni.Emit;

public sealed record NativeOutputFiles(string Program, IReadOnlyList<string> Beside)
{
    public string? Replaced { get; init; }
}

public sealed record NativeInput(string LocalPath, string Source);

public static class NativeOutput
{
    public const string RecordStart = "Agni native program";

    private static readonly string[] ProgramEndings = [".pdb", ".runtimeconfig.json", ".deps.json", ".agni-database", ".agni-runtime-files"];

    private static readonly string[] SharedLibraries =
        ["Agni.Runtime", "Agni.Database", "Agni.Sql", "Agni.Sqlite", "Agni.Postgres", "Agni.SqlServer", "Agni.Redis"];

    private static StringComparer Names => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static string FileName(string program) => OperatingSystem.IsWindows() ? program + ".exe" : program;

    public static async Task PrepareAsync(string program, string outputFolder, Action? waiting, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        string folder = OutputLock.ResolveOutputFolder(outputFolder);
        string lockPath = OutputLock.PathBeside(folder);
        bool made = !Directory.Exists(folder);
        using IDisposable exclusive = await OutputLock.TakeAsync(lockPath, waiting, cancellationToken).ConfigureAwait(false);
        OutputFiles.Remove(OutputFiles.Stage(folder));
        string name = FileName(program);
        Dictionary<string, string> earlier = await ReadRecordAsync(Path.Combine(Path.GetDirectoryName(lockPath)!, RecordName(folder, program)), cancellationToken).ConfigureAwait(false);
        await RefuseForeignAsync(folder, outputFolder, name, null, earlier, cancellationToken).ConfigureAwait(false);
        if (made && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }

    public static async Task<NativeOutputFiles> PublishAsync(string program, string built, IReadOnlyList<string> beside, IReadOnlyList<NativeInput> inputs,
        string outputFolder, Action? waiting, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        ArgumentNullException.ThrowIfNull(beside);
        ArgumentNullException.ThrowIfNull(inputs);
        string folder = OutputLock.ResolveOutputFolder(outputFolder);
        string lockPath = OutputLock.PathBeside(folder);
        using IDisposable exclusive = await OutputLock.TakeAsync(lockPath, waiting, cancellationToken).ConfigureAwait(false);
        var files = new Dictionary<string, string>(Names) { [FileName(program)] = built };
        foreach (string file in beside)
        {
            if (!files.TryAdd(Path.GetFileName(file), file))
            {
                throw new FileWriteException(Path.Combine(outputFolder, Path.GetFileName(file)), "two files of this program need the same name");
            }
        }

        string staging = OutputFiles.Stage(folder);
        try
        {
            string records = Path.GetDirectoryName(lockPath)!;
            string record = Path.Combine(records, RecordName(folder, program));
            Dictionary<string, string> earlier = await ReadRecordAsync(record, cancellationToken).ConfigureAwait(false);
            foreach ((string name, string source) in files)
            {
                await RefuseForeignAsync(folder, outputFolder, name, source, earlier, cancellationToken).ConfigureAwait(false);
            }

            var written = new Dictionary<string, string>(Names);
            foreach ((string name, string source) in files)
            {
                string staged = Path.Combine(staging, name);
                await OutputFiles.WriteAsync(Path.Combine(outputFolder, name), token =>
                {
                    token.ThrowIfCancellationRequested();
                    File.Copy(source, staged);
                    return Task.FromResult(true);
                }, cancellationToken).ConfigureAwait(false);
                written[name] = await FingerprintAsync(staged, cancellationToken).ConfigureAwait(false);
            }

            HashSet<string> remove = await UnusedAsync(folder, records, record, earlier, cancellationToken).ConfigureAwait(false);
            remove.UnionWith(await OldKindAsync(folder, program, inputs, cancellationToken).ConfigureAwait(false));
            string library = program + ".dll";
            string? replaced = remove.Contains(library) && File.Exists(Path.Combine(folder, library)) ? Path.Combine(outputFolder, library) : null;
            remove.ExceptWith(files.Keys);
            cancellationToken.ThrowIfCancellationRequested();
            OutputFiles.Commit(staging, folder, [.. remove.Order(StringComparer.Ordinal)]);
            RemoveEmptyFolders(folder, remove);
            await OutputFiles.WriteAsync(record, async token =>
            {
                await File.WriteAllLinesAsync(record, written.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => pair.Value + " " + pair.Key), token).ConfigureAwait(false);
                return true;
            }, CancellationToken.None).ConfigureAwait(false);
            return new NativeOutputFiles(Path.Combine(outputFolder, FileName(program)),
                [.. files.Keys.Where(name => !Names.Equals(name, FileName(program))).Order(StringComparer.Ordinal).Select(name => Path.Combine(outputFolder, name))])
            {
                Replaced = replaced,
            };
        }
        finally
        {
            OutputFiles.Remove(staging);
        }
    }

    private static string RecordName(string folder, string program) => Path.GetFileName(folder) + "." + program + ".native";

    private static async Task<Dictionary<string, string>> ReadRecordAsync(string path, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, string>(Names);
        if (!File.Exists(path))
        {
            return files;
        }

        foreach (string line in await File.ReadAllLinesAsync(path, cancellationToken).ConfigureAwait(false))
        {
            int space = line.IndexOf(' ', StringComparison.Ordinal);
            string name = line[(space + 1)..];
            if (space > 0 && name.Length > 0 && Path.GetFileName(name) == name && name is not ("." or ".."))
            {
                files[name] = line[..space];
            }
        }

        return files;
    }

    private static async Task RefuseForeignAsync(string folder, string outputFolder, string name, string? source, Dictionary<string, string> earlier, CancellationToken cancellationToken)
    {
        string target = Path.Combine(folder, name);
        if (Directory.Exists(target))
        {
            throw new FileWriteException(Path.Combine(outputFolder, name), "a directory occupies the output file's path");
        }

        if (!File.Exists(target))
        {
            return;
        }

        string found = await FingerprintAsync(target, cancellationToken).ConfigureAwait(false);
        if (found != earlier.GetValueOrDefault(name) && (source is null || found != await FingerprintAsync(source, cancellationToken).ConfigureAwait(false))
            && !await HasRecordAsync(target, cancellationToken).ConfigureAwait(false))
        {
            throw new FileWriteException(Path.Combine(outputFolder, name),
                "a file is there that Agni did not write, so it was left as it is. Move it out of the output folder or delete it, then build again");
        }
    }

    private static async Task<bool> HasRecordAsync(string path, CancellationToken cancellationToken)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(RecordStart + "\n")) >= 0;
    }

    private static async Task<HashSet<string>> UnusedAsync(string folder, string records, string own, Dictionary<string, string> earlier, CancellationToken cancellationToken)
    {
        var unused = new HashSet<string>(Names);
        foreach ((string name, string recorded) in earlier)
        {
            string path = Path.Combine(folder, name);
            if (File.Exists(path) && await FingerprintAsync(path, cancellationToken).ConfigureAwait(false) == recorded)
            {
                unused.Add(name);
            }
        }

        if (unused.Count > 0)
        {
            foreach (string other in Directory.EnumerateFiles(records, Path.GetFileName(folder) + ".*.native"))
            {
                if (!Names.Equals(other, own))
                {
                    unused.ExceptWith((await ReadRecordAsync(other, cancellationToken).ConfigureAwait(false)).Keys);
                }
            }
        }

        return unused;
    }

    private static async Task<HashSet<string>> OldKindAsync(string folder, string program, IReadOnlyList<NativeInput> inputs, CancellationToken cancellationToken)
    {
        var remove = new HashSet<string>(Names);
        string library = program + ".dll";
        if (!File.Exists(Path.Combine(folder, program + ".runtimeconfig.json"))
            || !await IsAgniProgramAsync(Path.Combine(folder, library), cancellationToken).ConfigureAwait(false))
        {
            return remove;
        }

        remove.Add(library);
        remove.UnionWith(ProgramEndings.Select(ending => program + ending));
        if (Directory.EnumerateFiles(folder).Select(static path => Path.GetFileName(path))
            .Any(name => !remove.Contains(name) && (name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))))
        {
            return remove;
        }

        remove.UnionWith(SharedLibraries.Select(static name => name + ".dll"));
        foreach (NativeInput input in inputs)
        {
            string name = input.LocalPath.Replace('/', Path.DirectorySeparatorChar);
            string copy = Path.GetFullPath(Path.Combine(folder, name));
            if (copy.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(copy)
                && await FingerprintAsync(input.Source, cancellationToken).ConfigureAwait(false) == await FingerprintAsync(copy, cancellationToken).ConfigureAwait(false))
            {
                remove.Add(name);
            }
        }

        return remove;
    }

    private static async Task<bool> IsAgniProgramAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        try
        {
            using var image = new PEReader(new MemoryStream(bytes));
            if (!image.HasMetadata || image.PEHeaders.CorHeader?.EntryPointTokenOrRelativeVirtualAddress is null or 0)
            {
                return false;
            }

            MetadataReader reader = image.GetMetadataReader();
            return reader.AssemblyReferences.Any(handle => reader.StringComparer.Equals(reader.GetAssemblyReference(handle).Name, "Agni.Runtime"));
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static void RemoveEmptyFolders(string folder, IEnumerable<string> removed)
    {
        foreach (string name in removed)
        {
            for (string? parent = Path.GetDirectoryName(name); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
            {
                string path = Path.Combine(folder, parent);
                try
                {
                    if (!Directory.Exists(path) || Directory.EnumerateFileSystemEntries(path).Any())
                    {
                        break;
                    }

                    Directory.Delete(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    break;
                }
            }
        }
    }

    private static async Task<string> FingerprintAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }
}
