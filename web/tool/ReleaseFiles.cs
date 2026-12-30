using System.Security.Cryptography;
using AgniWatch;

namespace AgniWeb.Tool;

internal sealed record ReleaseFile(string Name, long Length, string Sha256);

internal static class ReleaseFiles
{
    private const string Unreadable = "A file for the server is missing or cannot be read. Check bin and web.settings and build again.";
    private const string Unsafe = "The files for the server must be ordinary files directly in bin, with only web.settings in the project folder. Do not use links.";
    private const string Changed = "The files for the server changed while the parts list was being made. Build again.";
    private const FileAttributes Special = FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint;

    private sealed record Input(string Path, long Length, DateTime Written);

    internal static async Task<IReadOnlyList<ReleaseFile>> ReadAsync(string source, BuiltProgram built, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(source)) ?? throw new NotBuiltException(Unsafe);
            string bin = Path.Combine(folder, "bin");
            string program = Path.GetFileNameWithoutExtension(source) + (OperatingSystem.IsWindows() ? ".exe" : "");
            if (Path.GetFileName(built.File) != program)
            {
                throw new NotBuiltException("The program made by Agni has the wrong name. Check the source file and build again.");
            }

            List<Input> inputs = Inspect(folder, bin, built, cancellationToken);
            List<ReleaseFile> files = [];
            foreach (Input input in inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await using FileStream stream = OperatingSystem.IsWindows()
                    ? new(input.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan)
                    : SecretFileHandle.OpenUnix(input.Path);
                if (!stream.CanSeek || (File.GetAttributes(input.Path) & Special) != 0 || (File.GetAttributes(bin) & Special) != FileAttributes.Directory)
                {
                    throw new NotBuiltException(Unsafe);
                }

                CheckFile(input, stream);
                byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                CheckFile(input, stream);
                if (stream.Position != input.Length)
                {
                    throw new NotBuiltException(Changed);
                }

                files.Add(new(Path.GetFileName(input.Path), input.Length, Convert.ToHexStringLower(hash)));
            }

            if (!inputs.SequenceEqual(Inspect(folder, bin, built, cancellationToken)))
            {
                throw new NotBuiltException(Changed);
            }

            return files.AsReadOnly();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new NotBuiltException(Unreadable);
        }
    }

    private static void CheckFile(Input input, FileStream stream)
    {
        if (stream.Length != input.Length || File.GetLastWriteTimeUtc(stream.SafeFileHandle) != input.Written)
        {
            throw new NotBuiltException(Changed);
        }
    }

    private static List<Input> Inspect(string folder, string bin, BuiltProgram built, CancellationToken cancellationToken)
    {
        if ((File.GetAttributes(bin) & Special) != FileAttributes.Directory)
        {
            throw new NotBuiltException(Unsafe);
        }

        List<Input> files = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string? resolved = null;
        foreach (string path in new[] { built.File, Path.Combine(bin, FrontProgram.FileName) }.Concat(built.Beside))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            string? parent = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.')
                || name.Equals("web.settings", StringComparison.OrdinalIgnoreCase)
                || name.Any(static c => char.IsControl(c) || c is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                || !(string.Equals(parent, "bin", comparison) || string.Equals(parent, bin, comparison)
                    || string.Equals(parent, resolved ??= Path.Combine(Resolve(new(folder)), "bin"), comparison)))
            {
                throw new NotBuiltException(Unsafe);
            }

            Add(Path.Combine(bin, name));
        }

        string settings = Path.Combine(folder, "web.settings");
        if (SecretSource.Attributes(settings) is not null)
        {
            Add(settings);
        }

        return files;

        void Add(string path)
        {
            FileInfo file = new(path);
            if (!names.Add(file.Name))
            {
                throw new NotBuiltException("Two files for the server have the same name. Give them different names and build again.");
            }

            if (!file.Exists)
            {
                throw new NotBuiltException(Unreadable);
            }

            if ((file.Attributes & Special) != 0)
            {
                throw new NotBuiltException(Unsafe);
            }

            files.Add(new(path, file.Length, file.LastWriteTimeUtc));
        }
    }

    private static string Resolve(DirectoryInfo folder) =>
        folder.ResolveLinkTarget(returnFinalTarget: true)?.FullName
        ?? (folder.Parent is { } parent ? Path.Combine(Resolve(parent), folder.Name) : folder.FullName);
}
