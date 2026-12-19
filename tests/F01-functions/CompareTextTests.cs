using System.Globalization;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CompareTextTests
{
    private const string Smile = "\U0001F600";

    private const string LastBasic = "\uFFFF";

    private static readonly (string First, string Second, long Expected)[] Pairs =
    [
        ("Zebra", "apple", -1),
        ("apple", "Zebra", 1),
        ("apple", "apple", 0),
        ("", "", 0),
        ("", "a", -1),
        ("a", "", 1),
        ("apple", "apples", -1),
        ("é", "z", 1),
        ("e", "é", -1),
        ("Äpfel", "pear", 1),
        ("i", "I", 1),
        ("ı", "i", 1),
        (LastBasic, Smile, -1),
        (Smile, LastBasic, 1),
        ("\uE000", Smile, -1),
        (Smile, Smile, 0),
        ("a" + Smile, "a" + LastBasic, 1),
        ("\U0001F600", "\U0001F601", -1),
    ];

    private const string Program =
        "fn main() {\n"
        + "    print(\"{compare_text(\"Zebra\", \"apple\")} {compare_text(\"apple\", \"Zebra\")} {compare_text(\"apple\", \"apple\")}\")\n"
        + "    print(\"{compare_text(\"\", \"\")} {compare_text(\"\", \"a\")} {compare_text(\"é\", \"z\")} {compare_text(\"ı\", \"i\")} {compare_text(\"i\", \"I\")}\")\n"
        + "    print(\"{compare_text(\"\\u{FFFF}\", \"😀\")} {compare_text(\"😀\", \"\\u{E000}\")} {compare_text(\"😀\", \"😀\")}\")\n"
        + "    print(\"{compare_text(a: \"b\", b: \"a\")}\")\n"
        + "}\n";

    private const string Expected = "-1 1 0\n0 -1 1 1 1\n-1 1 0\n1\n";

    [Test]
    private static async Task Text_ordering_and_compare_text(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "The order is the order of whole characters not of utf16 units",
                static (_) =>
                {
                    Check.True(string.CompareOrdinal(LastBasic, Smile) > 0, "UTF-16 units put U+FFFF after the emoji");
                    Check.Equal(-1L, AgniText.Compare(LastBasic, Smile), "compare_text puts U+FFFF first");
                    string[] texts = ["", "a", "A", "Zebra", "apple", "é", "ß", "\uD7FF", "\uE000", LastBasic, Smile, "\U00010000", "a" + Smile, "a\uFFFD", "😀a", "日本"];
                    foreach (string first in texts)
                    {
                        foreach (string second in texts)
                        {
                            Check.Equal((long)Math.Sign(ByCodePoint(first, second)), AgniText.Compare(first, second), $"compare_text({Show(first)}, {Show(second)})");
                            Check.Equal(-AgniText.Compare(second, first), AgniText.Compare(first, second), $"swapped {Show(first)} and {Show(second)}");
                        }
                    }

                    return Task.CompletedTask;
                }),
            (
                "Compiled compare text matches the interpreter also with the culture of another country",
                static async cancellationToken =>
                {
                    CheckedFile checkedFile = Checker.Check(Parser.Parse(new SourceFile("compare.agni", Program)));
                    Check.True(!checkedFile.HasErrors, DiagnosticText.Format(checkedFile.AllDiagnostics));
                    using var interpreted = new StringWriter();
                    CoreRunResult expected = await CoreInterpreter.RunMainAsync(CoreLowering.Lower(checkedFile), interpreted, limits: null, cancellationToken).ConfigureAwait(false);
                    Check.Equal(Expected, interpreted.ToString().ReplaceLineEndings("\n"), "interpreted output");
                    Check.Equal(0, expected.ExitCode ?? 0, "interpreted exit code");

                    using CodeGenKit kit = CodeGenKit.Open("compare-text");
                    var files = await kit.CompileOrFailAsync(Program, "compare.agni", cancellationToken).ConfigureAwait(false);
                    ProcessResult plain = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
                    Check.Equal(0, plain.ExitCode, "exit code. " + plain.Error);
                    Check.Equal(Expected, plain.Output, "compiled output");

                    string config = Directory.GetFiles(kit.OutputFolder, "*.runtimeconfig.json").Single();
                    string invariant = await File.ReadAllTextAsync(config, cancellationToken).ConfigureAwait(false);
                    Check.Contains("\"System.Globalization.Invariant\": true", invariant);
                    await File.WriteAllTextAsync(config, invariant.Replace("\"System.Globalization.Invariant\": true", "\"System.Globalization.Invariant\": false", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
                    foreach (string culture in (string[])["tr_TR.UTF-8", "sv_SE.UTF-8", "de_DE.UTF-8", "ja_JP.UTF-8"])
                    {
                        var environment = new Dictionary<string, string?>(StringComparer.Ordinal) { ["LANG"] = culture, ["LC_ALL"] = culture };
                        ProcessResult run = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [files.ProgramPath], kit.Folder, environment, cancellationToken).ConfigureAwait(false);
                        if (run.ExitCode != 0 && run.Error.Contains("ICU", StringComparison.Ordinal))
                        {
                            return;
                        }

                        Check.Equal(0, run.ExitCode, $"exit code under {culture}. " + run.Error);
                        Check.Equal(Expected, run.Output.ReplaceLineEndings("\n"), $"compiled output under the culture {culture}");
                    }
                }),
            (
                "Compare text takes two texts and gives an int",
                static (_) =>
                {
                    Accepted(CheckText("fn first(a: Text, b: Text) -> Bool {\n    return compare_text(a, b) < 0\n}\n"));
                    RejectedWith("fn f() -> Int {\n    return compare_text(\"a\", 1)\n}\n", DiagnosticCodes.TypeMismatch);
                    RejectedWith("fn f() -> Int {\n    return compare_text(\"a\")\n}\n", DiagnosticCodes.WrongArgumentCount);
                    RejectedWith("fn f() -> Text {\n    return compare_text(\"a\", \"b\")\n}\n", DiagnosticCodes.TypeMismatch);
                    Diagnostic own = Only(CheckText("fn compare_text(a: Text, b: Text) -> Int {\n    return 0\n}\n"), DiagnosticCodes.FunctionDeclaredTwice);
                    Check.Contains("built-in", own.Message);
                    return Task.CompletedTask;
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Texts are ordered by character code",
                static (_) =>
                {
                    foreach ((string first, string second, long expected) in Pairs)
                    {
                        Check.Equal(expected, AgniText.Compare(first, second), $"compare_text({Show(first)}, {Show(second)})");
                    }

                    return Task.CompletedTask;
                }),
            (
                "Compare text gives the right answers when interpreted",
                static async cancellationToken =>
                {
                    CoreKit.Run run = await CoreKit.RunAsync(Program, cancellationToken, path: "compare.agni").ConfigureAwait(false);
                    CoreKit.Finished(run);
                    Check.Equal(Expected, run.Output, "output");
                }),
            (
                "Ordering operators on text stay refused and point to compare text",
                static (_) =>
                {
                    foreach (string op in (string[])["<", "<=", ">", ">="])
                    {
                        Diagnostic d = RejectedWith($"fn f(a: Text, b: Text) -> Bool {{\n    return a {op} b\n}}\n", DiagnosticCodes.OperatorNotForType);
                        Check.Contains("compare_text(a, b)", d.Message);
                        Check.Contains("by character code", d.Message);
                    }
                    return Task.CompletedTask;
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    private static int ByCodePoint(string first, string second)
    {
        int[] a = [.. first.EnumerateRunes().Select(static r => r.Value)];
        int[] b = [.. second.EnumerateRunes().Select(static r => r.Value)];
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] != b[i])
            {
                return a[i].CompareTo(b[i]);
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    private static string Show(string text)
    {
        var shown = new StringBuilder("\"");
        foreach (Rune rune in text.EnumerateRunes())
        {
            shown.Append(rune.Value < 128 ? rune.ToString() : "U+" + rune.Value.ToString("X4", CultureInfo.InvariantCulture));
        }

        return shown.Append('"').ToString();
    }
}
