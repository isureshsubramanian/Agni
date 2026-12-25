using System.Security.Cryptography;
using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal static class StaticFileCopies
{
    public static string FolderName(string programPath) => Path.GetFileNameWithoutExtension(programPath) + WebStaticTable.FolderEnd;

    public static async Task<string?> WriteAsync(CoreProgram program, string staging, string programPath, CancellationToken cancellationToken)
    {
        string folder = Path.Combine(staging, FolderName(programPath));
        var copied = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreStaticLine line in program.StaticFiles)
        {
            foreach (WebStaticFile file in line.Shape.Files.Where(file => copied.Add(file.Hash)))
            {
                string source = Path.Combine(line.SourceFolder, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                string copy = Path.Combine(folder, file.Hash);
                await OutputFiles.CopyRuntimeAsync(source, copy, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(await HashAsync(copy, cancellationToken).ConfigureAwait(false), file.Hash, StringComparison.Ordinal))
                {
                    return $"The file '{file.RelativePath}' of the static folder '{line.Shape.Folder}' changed while the program was built. Build again.";
                }
            }
        }

        return null;
    }

    public static void RemoveOld(CoreProgram program, string outputFolder, string programPath)
    {
        string folder = Path.Combine(outputFolder, FolderName(programPath));
        if (!Directory.Exists(folder))
        {
            return;
        }

        var used = new HashSet<string>(program.StaticFiles.SelectMany(static line => line.Shape.Files.Select(static file => file.Hash)), StringComparer.Ordinal);
        try
        {
            foreach (string path in Directory.EnumerateFiles(folder).Where(path => IsCopy(Path.GetFileName(path)) && !used.Contains(Path.GetFileName(path))))
            {
                File.Delete(path);
            }

            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            _ = problem;
        }
    }

    private static bool IsCopy(string name) => name.Length == 2 * SHA256.HashSizeInBytes && name.All(char.IsAsciiHexDigitLower);

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        var content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (content.ConfigureAwait(false))
        {
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken).ConfigureAwait(false));
        }
    }
}
