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

    public const string SaveRaceHookVariable = "AGNI_TEST_SAVE_RACE";

    public static async Task ReplaceAsync(string path, byte[] readBytes, byte[] bytes, CancellationToken cancellationToken)
    {
        string target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
        string name = ".agni-save-" + Guid.NewGuid().ToString("N");
        string staged = Path.Combine(Path.GetDirectoryName(target)!, name);
        string backup = Path.Combine(Path.GetDirectoryName(target)!, name + ".old");
        new FileStream(target, FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete).Dispose();
        byte[] now = await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
        if (!now.AsSpan().SequenceEqual(readBytes))
        {
            throw Changed();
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
            File.Move(target, backup);
            await SimulateSaveRaceAsync(backup).ConfigureAwait(false);
            try
            {
                File.Move(staged, target);
            }
            catch (IOException) when (File.Exists(target) || Directory.Exists(target))
            {
                throw Changed();
            }

            byte[] replaced = await File.ReadAllBytesAsync(backup, CancellationToken.None).ConfigureAwait(false);
            if (!replaced.AsSpan().SequenceEqual(readBytes))
            {
                File.Move(target, staged);
                File.Move(backup, target);
                throw Changed();
            }
        }
        finally
        {
            PutBack(staged, backup, target, readBytes);
        }
    }

    private static IOException Changed() =>
        new("the file was changed by another program while agni was running, so agni left it as it is; run the command again");

    private static async Task SimulateSaveRaceAsync(string backup)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(SaveRaceHookVariable)))
        {
            byte[] original = await File.ReadAllBytesAsync(backup, CancellationToken.None).ConfigureAwait(false);
            await File.WriteAllBytesAsync(backup, [0xEF, 0xBB, 0xBF, .. original], CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void PutBack(string staged, string backup, string target, byte[] readBytes)
    {
        try
        {
            if (File.Exists(backup) && !File.Exists(target) && !Directory.Exists(target))
            {
                File.Move(backup, target);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException("the file could not be put back; it is in '" + backup + "'", exception);
        }

        try
        {
            File.Delete(staged);
            if (File.Exists(backup) && File.ReadAllBytes(backup).AsSpan().SequenceEqual(readBytes))
            {
                File.Delete(backup);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = exception;
        }
    }

    public static async Task<HashSet<(string Function, string Body, string Fingerprint)>> ApprovedAsync(string path, string text, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, text)), cancellationToken).ConfigureAwait(false);
        var approved = new HashSet<(string Function, string Body, string Fingerprint)>();
        foreach (TestSyntax test in new FileSyntax(tree.Root).Tests)
        {
            SyntaxNode block = test.Body;
            SyntaxToken? title = (test.Title as SyntaxNode)?.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TextLiteral && !t.IsMissing);
            if (block.Kind == SyntaxKind.Block
                && title?.Token.TextValue is { } testName
                && TryParseApprovedExample(testName, out string function)
                && TryReadTrailingFingerprint(tree.File.Text, block.Span.End, out string fingerprint))
            {
                approved.Add((function, tree.TextOf(block).ReplaceLineEndings("\n"), fingerprint));
            }
        }

        return approved;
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
