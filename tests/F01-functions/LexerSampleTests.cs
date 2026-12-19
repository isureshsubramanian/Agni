using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using static Agni.Tests.Functions.LexerSupport;

namespace Agni.Tests.Functions;

internal static class LexerSampleTests
{
    private static async Task<string> SampleAsync(string name, CancellationToken cancellationToken)
    {
        string path = Path.Combine(Repo.Root, "tests", "F01-functions", "Samples", "model-c-" + name + ".agni");
        string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return text.ReplaceLineEndings("\n").TrimEnd('\n');
    }

    [Test]
    private static async Task Model_c_lexing(CancellationToken cancellationToken)
    {
        (string Label, string Input, Func<string, CancellationToken, Task> Verify)[] fixtures =
        [
            (
                "Model c statement ends fall where a reader expects",
                "sum",
                static async (input, cancellationToken) =>
                {
                    LexedFile sum = Lex(await SampleAsync(input, cancellationToken).ConfigureAwait(false));
                    int whileAt = sum.Tokens.ToList().FindIndex(t => t.Kind == TokenKind.WhileKeyword);
                    int braceAt = sum.Tokens.ToList().FindIndex(whileAt, t => t.Kind == TokenKind.OpenBrace);
                    Check.True(sum.Tokens.Skip(whileAt).Take(braceAt - whileAt).All(t => t.Kind != TokenKind.NewLine), "a while header with its promises is one statement");

                    LexedFile shapes = Lex(await SampleAsync("shapes", cancellationToken).ConfigureAwait(false));
                    int listAt = shapes.Tokens.ToList().FindIndex(t => t.Kind == TokenKind.OpenBracket);
                    int closeAt = shapes.Tokens.ToList().FindIndex(listAt, t => t.Kind == TokenKind.CloseBracket);
                    Check.True(shapes.Tokens.Skip(listAt).Take(closeAt - listAt).All(t => t.Kind != TokenKind.NewLine), "a list over four lines is one statement");

                    LexedFile lookup = Lex(await SampleAsync("lookup", cancellationToken).ConfigureAwait(false));
                    bool questionEndsLine = Enumerable.Range(0, lookup.Tokens.Count - 1)
                        .Any(i => lookup.Tokens[i].Kind == TokenKind.Question && lookup.Tokens[i + 1] is { Kind: TokenKind.NewLine, IsTentative: false });
                    Check.True(questionEndsLine, "a line ending in ? ends its statement");

                    LexedFile inventory = Lex(await SampleAsync("inventory", cancellationToken).ConfigureAwait(false));
                    Token mapClose = inventory.Tokens.First(t => t.Kind == TokenKind.Greater && t.EndsLine);
                    int mapCloseAt = inventory.Tokens.ToList().IndexOf(mapClose);
                    Check.True(inventory.Tokens[mapCloseAt + 1] is { Kind: TokenKind.NewLine, IsTentative: true }, "Map<Text, Int> at a line end gets a tentative end");
                }),
        ];
        await FunctionRows.RunAsync(
            fixtures,
            static row => row.Label,
            static (row, token) => row.Verify(row.Input, token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Model c programs lex cleanly and rebuild byte for byte",
                static async cancellationToken =>
                {
                    foreach (string name in (string[])["fizz", "shapes", "lookup", "inventory", "clamp", "sum"])
                    {
                        string program = await SampleAsync(name, cancellationToken).ConfigureAwait(false);
                        foreach (string text in (string[])[program + "\n", program.Replace("\n", "\r\n", StringComparison.Ordinal)])
                        {
                            LexedFile lexed = Lex(text);
                            Check.Equal(0, lexed.Diagnostics.Count, $"diagnostics in {name}");
                            Check.True(lexed.Tokens.All(t => !t.IsMalformed), $"no malformed token in {name}");
                            RoundTrips(lexed);
                        }
                    }
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
