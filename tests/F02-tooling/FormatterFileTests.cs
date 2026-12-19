using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Functions;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Tooling;

internal static class FormatterFileTests
{
    private static readonly string Slashes = new('/', 2);

    [Test]
    private static Task Formatting_preserves_and_normalizes_source(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("formatting source and syntax trees", Formatting_source_and_syntax_trees),
                ("messy files come out in the one standard form", Messy_files_come_out_in_the_one_standard_form),
                ("formatting comments", Formatting_comments),
                ("formatting is stable", Formatting_is_stable),
            ],
            cancellationToken);

    private static Task Formatting_source_and_syntax_trees(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Broken text", Broken_code_comes_back_unchanged_with_a_reason),
                ("Tree and source parity", Format_of_a_tree_gives_the_same_text_as_format_of_the_source),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Broken_code_comes_back_unchanged_with_a_reason(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string broken = "fn  f( {\r\n  let  = \n\n\n";
        FormatResult result = Formatter.FormatText(broken);
        Check.Equal(broken, result.Text, "text");
        Check.True(!result.IsFormatted, "not formatted");
        Check.Contains("syntax error", result.Reason ?? string.Empty);
        Check.Equal(broken, Formatter.Format(Parser.Parse(new SourceFile("a.agni", broken))), "Format on a tree");
    }

    private static async Task Format_of_a_tree_gives_the_same_text_as_format_of_the_source(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "fn f( ) {\nreturn\n}";
        SyntaxTree tree = Parser.Parse(new SourceFile("a.agni", text));
        Check.Equal(Format(text), Formatter.Format(tree), "formatted text");
    }

    private static async Task Messy_files_come_out_in_the_one_standard_form(CancellationToken cancellationToken)
    {
        foreach (string name in MessyNames)
        {
            string input = await ReadSampleAsync(name, cancellationToken).ConfigureAwait(false);
            string expected = await File.ReadAllTextAsync(SamplePath($"formatter-{name}.expected.agni"), cancellationToken).ConfigureAwait(false);
            Check.Equal(expected, Format(input), name);
        }
    }

    private static Task Formatting_comments(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Comments in code", Comments_keep_their_place),
                ("Only comments", A_file_of_only_comments_is_kept),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Comments_keep_their_place(CancellationToken cancellationToken)
    {
        string input = await ReadSampleAsync("comments", cancellationToken).ConfigureAwait(false);
        string output = Format(input);
        string[] before = [.. input.Split('\n').Select(line => line.Trim()).Where(line => line.Contains(Slashes, StringComparison.Ordinal))];
        string[] after = [.. output.Split('\n').Select(line => line.Trim()).Where(line => line.Contains(Slashes, StringComparison.Ordinal))];
        Check.Equal(before.Length, after.Length, "number of lines with comments");
        Check.Contains($"fn main() {{ {Slashes} opening note\n", output);
        Check.Contains($"    let a = 1 {Slashes} trailing a\n", output);
        Check.Contains($"\n    {Slashes} detached\n\n    let b = [\n", output);
        Check.Contains($"        1, {Slashes} one\n        {Slashes} between\n        2,\n    ]\n", output);
        Check.Contains($"    }} {Slashes} after if\n    {Slashes} last in body\n}}\n", output);
        Check.Contains($"fn two() {{\n    {Slashes} only a comment\n}}\n", output);
        Check.True(output.StartsWith($"{Slashes} first line, indented\n{Slashes} second line\n\nuse package", StringComparison.Ordinal), "file header comments");
    }

    private static async Task A_file_of_only_comments_is_kept(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = await File.ReadAllTextAsync(SamplePath("formatter-only-comments.agni"), cancellationToken).ConfigureAwait(false);
        Check.Equal($"{Slashes} one\n\n{Slashes} two\n{Slashes} three\n", Format(text), "formatted text");
    }

    private static Task Formatting_is_stable(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Sample idempotence", Formatting_twice_changes_nothing_on_every_sample),
                ("Mixed line ending idempotence", FormatAndFilterTests.Formatting_is_idempotent),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Formatting_twice_changes_nothing_on_every_sample(CancellationToken cancellationToken)
    {
        int formatted = 0;
        foreach ((string name, string text) in (await ParserSamplesAsync(cancellationToken).ConfigureAwait(false))
            .Concat(await MessySamplesAsync(cancellationToken).ConfigureAwait(false)))
        {
            FormatResult first = Formatter.FormatText(text);
            if (!first.IsFormatted)
            {
                continue;
            }

            formatted++;
            FormatResult second = Formatter.FormatText(first.Text);
            Check.True(second.IsFormatted, name + ": the formatted text parses");
            Check.Equal(first.Text, second.Text, name + ": second pass");
        }

        Check.True(formatted >= 10, $"at least 10 samples formatted, got {formatted}");
    }

    [Test]
    private static Task Formatting_preserves_sample_structure_and_invalid_files(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("formatting preserves sample structure", Formatting_preserves_sample_structure),
                ("samples that have syntax errors are not touched", Samples_that_have_syntax_errors_are_not_touched),
            ],
            cancellationToken);

    private static async Task Formatting_preserves_sample_structure(CancellationToken cancellationToken)
    {
        foreach ((string name, string text) in (await ParserSamplesAsync(cancellationToken).ConfigureAwait(false))
            .Concat(await MessySamplesAsync(cancellationToken).ConfigureAwait(false)))
        {
            FormatResult result = Formatter.FormatText(text);
            if (!result.IsFormatted)
            {
                continue;
            }

            Check.SameItems(Tokens(text), Tokens(result.Text), name + ": same tokens");
            SyntaxTree before = Parser.Parse(new SourceFile("a.agni", text));
            SyntaxTree after = Parser.Parse(new SourceFile("b.agni", result.Text));
            Check.True(OnlyNotYetSupported(after), name + ": no new errors");
            Check.Equal(before.Diagnostics.Count, after.Diagnostics.Count, name + ": same diagnostics");
            Check.Equal(Shape(before), Shape(after), name + ": tree shape");
        }
    }

    private static async Task Samples_that_have_syntax_errors_are_not_touched(CancellationToken cancellationToken)
    {
        foreach ((string name, string text) in await ParserSamplesAsync(cancellationToken).ConfigureAwait(false))
        {
            SyntaxTree tree = Parser.Parse(new SourceFile("a.agni", text));
            FormatResult result = Formatter.FormatWithReason(tree);
            Check.Equal(OnlyNotYetSupported(tree), result.IsFormatted, name + ": formatted exactly when there are no errors");
            if (!result.IsFormatted)
            {
                Check.Equal(text, result.Text, name + ": unchanged");
            }
        }
    }

    private static string Shape(SyntaxTree tree) =>
        string.Join(" ", tree.Root.DescendantTokens().Where(t => !t.IsSynthetic && !t.IsMissing).Select(t => t.Kind.ToString()).Where(k => k != "Comma"))
        + "|" + string.Join(",", tree.Root.DescendantNodesAndSelf().Select(n => n.Kind.ToString()));
}
