using Agni.Diagnostics;
using System.Text;
using Agni.Syntax;

namespace Agni.Cli;

internal static class SavedTestBodies
{
    public static async Task<HashSet<string>> OfAsync(string path, string text, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, text)), cancellationToken).ConfigureAwait(false);
        var bodies = new HashSet<string>(StringComparer.Ordinal);
        foreach (TestSyntax test in new FileSyntax(tree.Root).Tests)
        {
            SyntaxNode block = test.Body;
            if (block.Kind == SyntaxKind.Block)
            {
                bodies.Add(tree.TextOf(block).ReplaceLineEndings("\n"));
            }
        }

        return bodies;
    }

    public static async Task ReplaceAsync(string path, string readText, byte[] bytes, CancellationToken cancellationToken)
    {
        string target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
        string staged = Path.Combine(Path.GetDirectoryName(target)!, ".agni-save-" + Guid.NewGuid().ToString("N"));
        new FileStream(target, FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete).Dispose();
        byte[] now = await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
        int skip = now.Length >= 3 && now[0] == 0xEF && now[1] == 0xBB && now[2] == 0xBF ? 3 : 0;
        if (!string.Equals(new UTF8Encoding(false).GetString(now, skip, now.Length - skip), readText, StringComparison.Ordinal))
        {
            throw new IOException("the file was changed by another program while agni was running, so agni left it as it is; run the command again");
        }

        try
        {
            await using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(staged, File.GetUnixFileMode(target));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    File.Replace(staged, target, destinationBackupFileName: null);
                }
                catch (IOException) when (!File.Exists(target) && File.Exists(staged))
                {
                    File.Move(staged, target);
                }
            }
            else
            {
                File.Move(staged, target, overwrite: true);
            }
        }
        finally
        {
            PutBack(staged, target);
        }
    }

    private static void PutBack(string staged, string target)
    {
        try
        {
            if (!File.Exists(target) && File.Exists(staged))
            {
                File.Move(staged, target);
            }
            else
            {
                File.Delete(staged);
            }
        }
        catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException) && !File.Exists(target) && File.Exists(staged))
        {
            throw new IOException("the file could not be put back; its new text is in '" + staged + "'", exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = exception;
        }
    }

    public static string Block(string body) => "{\n" + body + "}";

    public static string Written(string sourceText, string original, string text) =>
        GeneratedTestCommand.UsesWindowsLineEndings(sourceText)
            ? text.ReplaceLineEndings("\r\n")
            : sourceText.TrimEnd(' ', '\t', '\r', '\n') + text[original.TrimEnd(' ', '\t', '\r', '\n').Length..];
}
