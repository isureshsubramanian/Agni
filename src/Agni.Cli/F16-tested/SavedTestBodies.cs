using Agni.Diagnostics;
using Agni.Fallbacks;
using System.Text;
using Agni.Syntax;

namespace Agni.Cli;

internal static class SavedTestBodies
{
    private static readonly string CommentMark = new('/', 2);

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

    public static async Task ReplaceAsync(string path, byte[] readBytes, byte[] bytes, CancellationToken cancellationToken)
    {
        using SourceWriteLock held = await SourceWriteLock.TakeAsync(path, cancellationToken).ConfigureAwait(false);
        await ReplaceLockedAsync(held, readBytes, bytes, cancellationToken).ConfigureAwait(false);
    }

    public static async Task ReplaceLockedAsync(SourceWriteLock held, byte[] readBytes, byte[] bytes, CancellationToken cancellationToken)
    {
        held.CheckTarget();
        if (held.MustWriteInPlace)
        {
            await WriteInPlaceAsync(held, readBytes, bytes, cancellationToken).ConfigureAwait(false);
            return;
        }

        using (held.OpenForWrite())
        {
        }

        string target = held.Target;
        string staged = Path.Combine(Path.GetDirectoryName(target)!, ".agni-save-" + Guid.NewGuid().ToString("N"));
        FileStream stream;
        try
        {
            stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        }
        catch (Exception exception) when (CanWriteInPlace(exception))
        {
            await WriteInPlaceAsync(held, readBytes, bytes, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                await Task.Run(() => stream.Flush(flushToDisk: true), cancellationToken).ConfigureAwait(false);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(staged, File.GetUnixFileMode(target));
            }

            byte[] now = await held.ReadAsync(cancellationToken).ConfigureAwait(false);
            CheckBytes(held, readBytes, now, cancellationToken);
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    File.Replace(staged, target, destinationBackupFileName: null);
                }
                else if (!SourceWriteLock.TryRenameUnix(staged, target))
                {
                    await WriteInPlaceAsync(held, readBytes, bytes, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                await WriteInPlaceAsync(held, readBytes, bytes, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                File.Delete(staged);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _ = exception;
            }
        }
    }

    private static bool CanWriteInPlace(Exception exception) =>
        exception is UnauthorizedAccessException
        || (!OperatingSystem.IsWindows() && exception is IOException { HResult: 16 or 18 or 30 });

    private static void CheckBytes(SourceWriteLock held, byte[] readBytes, byte[] now, CancellationToken cancellationToken)
    {
        held.CheckTarget();
        if (!now.AsSpan().SequenceEqual(readBytes))
        {
            throw new SourceChangedException(held.Target);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task WriteInPlaceAsync(SourceWriteLock held, byte[] readBytes, byte[] bytes, CancellationToken cancellationToken)
    {
        await using FileStream stream = held.OpenForWrite();
        byte[] now = await SourceWriteLock.ReadBytesAsync(stream, cancellationToken).ConfigureAwait(false);
        CheckBytes(held, readBytes, now, cancellationToken);
        stream.Position = 0;
        await stream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
        stream.SetLength(bytes.Length);
        await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
    }

    internal sealed class SourceChangedException(string path) : IOException(
        "the file was changed by another program while agni was running, so agni left it as it is; run the command again")
    {
        public string Path { get; } = path;
    }

    public static async Task<HashSet<(string Function, string Body, string Fingerprint)>> ApprovedAsync(string path, string text, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, text)), cancellationToken).ConfigureAwait(false);
        return [.. ApprovedTests(tree).Select(static t => (t.Function, t.Body, t.Fingerprint))];
    }

    public static IEnumerable<(string Name, string Function, string Body, string Fingerprint, string Contract)> ApprovedTests(SyntaxTree tree)
    {
        foreach (TestSyntax test in new FileSyntax(tree.Root).Tests)
        {
            SyntaxNode block = test.Body;
            SyntaxToken? title = (test.Title as SyntaxNode)?.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TextLiteral && !t.IsMissing);
            if (block.Kind == SyntaxKind.Block
                && title?.Token.TextValue is { } testName
                && TryParseApprovedExample(testName, out string function)
                && TryReadTrailingFingerprint(tree.File.Text, block.Span.End, out string fingerprint))
            {
                yield return (testName, function, tree.TextOf(block).ReplaceLineEndings("\n"), fingerprint, Formatter.OneLine(tree, block));
            }
        }
    }

    public static string RemoveApproved(SyntaxTree tree, HashSet<string> names)
    {
        string text = tree.File.Text;
        foreach (TestSyntax test in new FileSyntax(tree.Root).Tests.Reverse())
        {
            if ((test.Title as SyntaxNode)?.ChildTokens().FirstOrDefault()?.Token.TextValue is not { } name
                || !names.Contains(name) || !TryReadTrailingFingerprint(text, test.Body.Span.End, out _))
            {
                continue;
            }

            int end = text.IndexOf('\n', test.Body.Span.End);
            end = end < 0 ? text.Length : end + 1;
            int start = test.Node.Span.Start;
            text = text.Remove(start, end - start);
        }

        return text;
    }

    public static string AppendApproved(string source, string name, string body, string fingerprint)
    {
        string appended = SavedTest.Append(source, name, body);
        return appended[..^1] + " " + CommentMark + " " + fingerprint + "\n";
    }

    private static bool TryReadTrailingFingerprint(string source, int afterBlock, out string fingerprint)
    {
        int end = afterBlock;
        while (end < source.Length && source[end] is not ('\r' or '\n'))
        {
            end++;
        }

        ReadOnlySpan<char> tail = source.AsSpan(afterBlock, end - afterBlock).Trim([' ', '\t']);
        if (tail.StartsWith(CommentMark, StringComparison.Ordinal))
        {
            ReadOnlySpan<char> tag = tail[CommentMark.Length..].Trim([' ', '\t']);
            if (tag.Length == 4 && tag.ToString() is string hex && hex.All(char.IsAsciiHexDigitLower))
            {
                fingerprint = hex;
                return true;
            }
        }

        fingerprint = string.Empty;
        return false;
    }

    public static bool TryParseApprovedExample(string testName, out string function)
    {
        const string Marker = " approved example ";
        int index = testName.LastIndexOf(Marker, StringComparison.Ordinal);
        if (index > 0)
        {
            string digits = testName[(index + Marker.Length)..];
            if (digits.Length > 0 && digits.All(char.IsAsciiDigit))
            {
                function = testName[..index];
                return true;
            }
        }

        function = string.Empty;
        return false;
    }

    public static string Block(string body) => "{\n" + body + "}";

    public static string Written(string sourceText, string original, string text) =>
        GeneratedTestCommand.UsesWindowsLineEndings(sourceText)
            ? text.ReplaceLineEndings("\r\n")
            : sourceText.TrimEnd(' ', '\t', '\r', '\n') + text[original.TrimEnd(' ', '\t', '\r', '\n').Length..];
}
