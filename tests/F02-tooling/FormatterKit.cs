using Agni.Diagnostics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class FormatterKit
{
    public static readonly string[] MessyNames = ["messy-basic", "messy-lists", "messy-blocks", "comments", "text"];

    public static string Format(string text)
    {
        FormatResult result = Formatter.FormatText(text);
        Check.True(result.IsFormatted, "expected the file to be formatted but got: " + result.Reason);
        return result.Text;
    }

    public static void Same(string expected, string input) => Check.Equal(expected, Format(input), "formatted text");

    public static void CheckLayouts(
        (string Label, (string Expected, string Input)[] Cases)[] rows,
        CancellationToken cancellationToken)
    {
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int index = 0; index < row.Cases.Length; index++)
            {
                (string expected, string input) = row.Cases[index];
                try
                {
                    Same(expected, input);
                }
                catch (CheckFailedException failure)
                {
                    throw new CheckFailedException($"{row.Label}, case {index + 1}: {failure.Message}", failure);
                }
            }
        }
    }

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F02-tooling", "Samples", name);

    public static Task<string> ReadSampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath("formatter-" + name + ".agni"), cancellationToken);

    public static async Task<List<(string Name, string Text)>> ParserSamplesAsync(CancellationToken cancellationToken)
    {
        string folder = Path.Combine(Repo.Root, "tests", "F01-functions", "Samples");
        var samples = new List<(string Name, string Text)>();
        foreach (string path in Directory.GetFiles(folder, "*.agni").Order(StringComparer.Ordinal))
        {
            samples.Add((Path.GetFileName(path), await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)));
        }

        return samples;
    }

    public static async Task<List<(string Name, string Text)>> MessySamplesAsync(CancellationToken cancellationToken)
    {
        var samples = new List<(string Name, string Text)>();
        foreach (string name in MessyNames)
        {
            samples.Add((name, await ReadSampleAsync(name, cancellationToken).ConfigureAwait(false)));
        }

        return samples;
    }

    public static List<string> Tokens(string text)
    {
        LexedFile lexed = Lexer.LexWithoutStatementEnds(new SourceFile("t.agni", text));
        var kept = new List<(TokenKind Kind, string Text)>();
        foreach (Token token in lexed.Tokens.Where(t => t.Kind != TokenKind.EndOfFile))
        {
            if (token.Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.Greater && kept.Count > 0 && kept[^1].Kind == TokenKind.Comma)
            {
                kept.RemoveAt(kept.Count - 1);
            }

            if (token.Kind == TokenKind.GreaterGreater)
            {
                kept.Add((TokenKind.Greater, ">"));
                kept.Add((TokenKind.Greater, ">"));
                continue;
            }

            kept.Add((token.Kind, lexed.TextOf(token)));
        }

        return [.. kept.Select(t => $"{t.Kind}:{t.Text}")];
    }

    public static bool OnlyNotYetSupported(SyntaxTree tree) =>
        tree.Diagnostics.All(d => d.Code == DiagnosticCodes.NotYetSupported.Code);
}
