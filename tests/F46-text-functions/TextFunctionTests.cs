using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Formats;
using Agni.Obligations;
using Agni.Runtime;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.TextFunctionGroup;

internal static class TextFunctionTests
{
    private const string Values =
        "    let csv = \"a,,b\"\n"
        + "    let empty = \"\"\n"
        + "    let emoji = \"\\u{1F600}=\\u{1F601}\"\n"
        + "    let words = [\"x\", \"y\", \"z\"]\n"
        + "    let none: List<Text> = []\n";

    private static readonly (string Label, string Expression, string Expected)[] Runs =
    [
        ("split keeps an empty piece in the middle (T-2)", "{csv.split(\",\")}", "[\"a\", \"\", \"b\"]"),
        ("split keeps empty pieces at both ends", "{\",a,\".split(\",\")}", "[\"\", \"a\", \"\"]"),
        ("splitting empty text gives one empty piece", "{empty.split(\",\")}", "[\"\"]"),
        ("split without a match gives the whole text", "{csv.split(\";\")}", "[\"a,,b\"]"),
        ("split by several characters goes left to right", "{\"aXXXb\".split(\"XX\")}", "[\"a\", \"Xb\"]"),
        ("split next to an emoji", "{emoji.split(\"=\")}", "[\"\U0001F600\", \"\U0001F601\"]"),
        ("lines accepts both line ends and adds no last line (T-6)", "{\"a\\u{D}\\nb\\n\\nc\\n\".lines()}", "[\"a\", \"b\", \"\", \"c\"]"),
        ("lines without a line end at the end", "{\"a\\nb\".lines()}", "[\"a\", \"b\"]"),
        ("empty text has no lines", "{empty.lines()} {empty.lines().length}", "[] 0"),
        ("one line end is one empty line", "{\"\\n\".lines()} {\"\\u{D}\\n\".lines()}", "[\"\"] [\"\"]"),
        ("a carriage return alone ends no line", "{\"a\\u{D}b\\u{D}\".lines().length}", "1"),
        ("join puts the separator between items", "{words.join(\", \")}", "x, y, z"),
        ("join of no items, one item and an empty separator", "[{none.join(\",\")}] [{[\"a\"].join(\",\")}] [{words.join(\"\")}]", "[] [a] [xyz]"),
        ("join undoes split", "{csv.split(\",\").join(\",\") == csv}", "true"),
        ("trim removes every Unicode blank at both ends (T-4)", "[{\"\\u{A0}\\t a b \\u{2003}\\u{3000}\\u{D}\\n\".trim()}]", "[a b]"),
        ("trim of blanks only and of nothing", "[{\" \\n\".trim()}] [{empty.trim()}]", "[] []"),
        ("trim keeps an invisible character that is not a blank", "{\"\\u{200B}a\".trim().length}", "2"),
        ("find gives the first place, counted in whole characters (T-5)", "{emoji.find(\"=\")} {emoji.find(\"\\u{1F601}\")} {csv.find(\",\")}", "Some(1) Some(2) Some(1)"),
        ("find without a match", "{csv.find(\"z\")} {empty.find(\"z\")}", "None None"),
        ("find of the empty text is place 0 (T-3)", "{csv.find(\"\")} {empty.find(\"\")}", "Some(0) Some(0)"),
        ("find has no letter case or accent rules", "{\"\\u{E9}\".find(\"e\")} {\"A\".find(\"a\")}", "None None"),
        ("replace swaps every match, left to right", "{\"aaa\".replace(\"aa\", \"b\")} {csv.replace(\",\", \"--\")} {csv.replace(part: \",\", replacement: \"\")}", "ba a----b ab"),
        ("replace does not look inside what it put in", "{\"ab\".replace(\"a\", \"aa\")}", "aab"),
        ("capital letters keep the number of characters (T-7)", "{\"stra\\u{DF}e\".to_upper()} {\"\\u{FB01}\".to_upper().length} {\"title\".to_upper()} {\"\\u{E9}\".to_upper()}", "STRA\u00DFE 1 TITLE \u00C9"),
        ("small letters", "{\"\\u{C0}B1\".to_lower()} {\"\\u{130}\".to_lower().length} {\"I\".to_lower()}", "\u00E0b1 1 i"),
        ("letters above U+FFFF change too", "{\"\\u{10428}\".to_upper() == \"\\u{10400}\"} {\"\\u{10400}\".to_lower() == \"\\u{10428}\"}", "true true"),
        ("whole numbers (T-8)", "{\"42\".to_int()} {\"-42\".to_int()} {\"+42\".to_int()} {\"007\".to_int()} {\"-0\".to_int()}", "Ok(42) Ok(-42) Ok(42) Ok(7) Ok(0)"),
        ("the smallest and largest Int", "{\"-9223372036854775808\".to_int()} {\"9223372036854775807\".to_int()}", "Ok(-9223372036854775808) Ok(9223372036854775807)"),
        ("one past the largest Int", "{\"9223372036854775808\".to_int()}", "Err(\"'9223372036854775808' does not fit in an Int\")"),
        ("not whole numbers", "{\"abc\".to_int()} {\" 42\".to_int()} {\"1,000\".to_int()} {\"1.0\".to_int()}", "Err(\"'abc' is not a whole number\") Err(\"' 42' is not a whole number\") Err(\"'1,000' is not a whole number\") Err(\"'1.0' is not a whole number\")"),
        ("a sign or nothing is no number", "{empty.to_int()} {\"-\".to_int()} {\"+-1\".to_int()} {\"--1\".to_int()}", "Err(\"'' is not a whole number\") Err(\"'-' is not a whole number\") Err(\"'+-1' is not a whole number\") Err(\"'--1' is not a whole number\")"),
        ("digits of other scripts and a NUL are refused", "{\"\\u{664}\\u{662}\".to_int()} {\"1\\u{0}\".to_int() == Ok(1)}", "Err(\"'\u0664\u0662' is not a whole number\") false"),
        ("decimals", "{\"1.5\".to_float()} {\".5\".to_float()} {\"1e3\".to_float()} {\"-2.5E-1\".to_float()} {\"7\".to_float()} {\"1.\".to_float()}", "Ok(1.5) Ok(0.5) Ok(1000.0) Ok(-0.25) Ok(7.0) Ok(1.0)"),
        ("not decimals", "{\"1,5\".to_float()} {\"NaN\".to_float()} {\"Infinity\".to_float()} {\" 1.5\".to_float()}", "Err(\"'1,5' is not a decimal number\") Err(\"'NaN' is not a decimal number\") Err(\"'Infinity' is not a decimal number\") Err(\"' 1.5' is not a decimal number\")"),
        ("pieces of a decimal are no decimal", "{\".\".to_float()} {\"e3\".to_float()} {\"1e\".to_float()} {\"1.2.3\".to_float()}", "Err(\"'.' is not a decimal number\") Err(\"'e3' is not a decimal number\") Err(\"'1e' is not a decimal number\") Err(\"'1.2.3' is not a decimal number\")"),
        ("a decimal too big for Float", "{\"1e999\".to_float()} {\"-1e999\".to_float()}", "Err(\"'1e999' does not fit in a Float\") Err(\"'-1e999' does not fit in a Float\")"),
        ("a long text is cut in the message", "{\"" + new string('x', 61) + "\".to_int()}", "Err(\"'" + new string('x', 60) + "...' is not a whole number\")"),
        ("calls follow each other", "{\" A=1 \".trim().to_lower().split(\"=\")[1].to_int()}", "Ok(1)"),
    ];

    [Test(Smoke = true)]
    private static async Task Every_function_gives_the_same_answer_in_the_interpreter_and_compiled_code(CancellationToken cancellationToken)
    {
        string source = "fn main() {\n" + Values + string.Concat(Runs.Select(static r => "    print(\"" + r.Expression + "\")\n")) + "}\n";
        CoreKit.Run interpreted = await CoreKit.RunAsync(source, cancellationToken, path: "f46runs.agni").ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        string[] lines = interpreted.Output.Split('\n');
        for (int i = 0; i < Runs.Length; i++)
        {
            Check.Equal(Runs[i].Expected, i < lines.Length ? lines[i] : "(no line)", Runs[i].Label + " (interpreter)");
        }

        await BehaviourKit.SameAsInterpreterAsync("f46runs", source, string.Concat(Runs.Select(static r => r.Expected + "\n")), 0, null, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task An_empty_text_to_look_for_stops_with_the_same_message(CancellationToken cancellationToken)
    {
        foreach ((string label, string name, string source, string output, string stop) in (ValueTuple<string, string, string, string, string>[])
        [
            (
                "split",
                "f46split",
                "fn cut(t: Text, by: Text) -> Int {\n    return t.split(by).length\n}\n\nfn main() {\n    print(\"{cut(\"a-b\", \"-\")}\")\n    print(\"{cut(\"a-b\", \"\")}\")\n}\n",
                "2\n",
                "Agni stopped the program: the text to look for is empty in t.split(by) at f46split.agni:2:14"
            ),
            (
                "replace, even in empty text",
                "f46replace",
                "fn main() {\n    let part = \"\"\n    let t = \"\"\n    print(t.replace(part, \"-\"))\n}\n",
                string.Empty,
                "Agni stopped the program: the text to look for is empty in t.replace(part, \"-\") at f46replace.agni:4:13"
            ),
        ])
        {
            try
            {
                await BehaviourKit.SameAsInterpreterAsync(name, source, output, ProgramStop.ExitCode, stop, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException(label + ": " + failure.Message, failure);
            }
        }
    }

    [FieldPattern("INV-[A-Z]{2}-[0-9]{4}")]
    private sealed class Invoice;

    [FieldPattern(@"[a-f]{2}\.[1-8]")]
    private sealed class Section;

    [FieldPattern("[a-Z]")]
    private sealed class MixedRange;

    [FieldPattern("[0-9]+")]
    private sealed class VariableLength;

    [FieldPattern("X{0}")]
    private sealed class Zero;

    [FieldPattern("X{256}")]
    private sealed class Maximum;

    [FieldPattern("X{256}Y")]
    private sealed class OverWidth;

    [FieldPattern("X{999999999999999999999}")]
    private sealed class OverCount;

    [Test]
    private static Task Types_are_known_and_misuse_is_refused(CancellationToken cancellationToken)
    {
        DeclaredDataRows.CsvRows(cancellationToken);
        DeclaredDataRows.SettingsRows(cancellationToken);
        (Func<string?, FormatResult> CheckField, string? Value, FormatResult Result)[] formats =
        [
            (FieldFormat.Check<Invoice>, "INV-AB-0012", FormatResult.Match),
            (FieldFormat.Check<Invoice>, "INV-ab-0012", FormatResult.NoMatch),
            (FieldFormat.Check<Invoice>, "INV-AB-0012\n", FormatResult.NoMatch),
            (FieldFormat.Check<Invoice>, "INV-AB-001\u0662", FormatResult.NoMatch),
            (FieldFormat.Check<Invoice>, null, FormatResult.InvalidInput),
            (FieldFormat.Check<Section>, "fa.8", FormatResult.Match),
            (FieldFormat.Check<Section>, "fax8", FormatResult.NoMatch),
            (FieldFormat.Check<Section>, "fa.9", FormatResult.NoMatch),
            (FieldFormat.Check<MixedRange>, "a", FormatResult.InvalidPattern),
            (FieldFormat.Check<VariableLength>, "1", FormatResult.InvalidPattern),
            (FieldFormat.Check<Zero>, "", FormatResult.InvalidPattern),
            (FieldFormat.Check<object>, "x", FormatResult.InvalidPattern),
            (FieldFormat.Check<Maximum>, new string('X', 256), FormatResult.Match),
            (FieldFormat.Check<Maximum>, new string('X', 257), FormatResult.LimitExceeded),
            (FieldFormat.Check<OverWidth>, "", FormatResult.LimitExceeded),
            (FieldFormat.Check<OverCount>, "", FormatResult.LimitExceeded),
        ];
        foreach (var row in formats)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(row.Result, row.CheckField(row.Value));
        }

        Accepted(CheckText(
            "fn use_all(t: Text, parts: List<Text>) -> Text {\n    let pieces: List<Text> = t.split(separator: \",\")\n    let rows: List<Text> = t.lines()\n    let place: Int? = t.find(part: \"=\")\n"
            + "    let whole: Result<Int, Text> = t.to_int()\n    let decimal: Result<Float, Text> = t.to_float()\n"
            + "    return \"{pieces}{rows}{place}{whole}{decimal}{parts.join(separator: t.trim())}{t.replace(\"a\", \"\").to_upper().to_lower()}\"\n}\n\nfn main() {\n    print(use_all(\"a\", []))\n}\n"));

        foreach ((string label, string body, DiagnosticCodeInfo code, string message) in (ValueTuple<string, string, DiagnosticCodeInfo, string>[])
        [
            ("split by a written empty text (T-3)", "let n = t.split(\"\")", DiagnosticCodes.EmptyTextToFind, "'.split()' looks for an empty text here, so this line would always stop the program."),
            ("replace of a written empty text, labelled", "let n = t.replace(part: (\"\"), replacement: \"-\")", DiagnosticCodes.EmptyTextToFind, "'.replace()' looks for an empty text here, so this line would always stop the program."),
            ("join on a list of numbers", "let n = [1, 2].join(\",\")", DiagnosticCodes.TypeMismatch, "'.join(separator)' works on a List<Text>; this value is List<Int>."),
            ("a number as separator", "let n = t.split(1)", DiagnosticCodes.TypeMismatch, "Parameter 'separator' of 'split' is Text, but this is Int."),
            ("replace with one argument", "let n = t.replace(\"a\")", DiagnosticCodes.WrongArgumentCount, "'replace' takes 2 arguments"),
            ("trim with an argument", "let n = t.trim(\" \")", DiagnosticCodes.WrongArgumentCount, "'trim' takes no arguments"),
            ("the wrong label", "let n = t.find(text: \"a\")", DiagnosticCodes.ArgumentNameMismatch, "This argument is labelled 'text', but the parameter of 'find' in this position is 'part'."),
            ("a function read without brackets", "let n = t.trim", DiagnosticCodes.UnknownField, "'trim' is a function of a Text; call it with brackets: '.trim(...)'."),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            Diagnostic found = BodyRejectedWith("    let t = \"abc\"\n    " + body + "\n    print(\"{n}\")", code);
            Check.True(found.Message.StartsWith(message, StringComparison.Ordinal), $"{label}: the message starts with \"{message}\", but it is \"{found.Message}\"");
        }

        Accepted(CheckText("type Tidy = Text where value == value.trim() and value.split(\",\").length <= 3\n\nfn main() {\n    let t: Tidy = \"a\"\n    print(t)\n}\n"));
        const string Cut = "fn cut(p: Text) -> Bool {\n    return BODY\n}\n\ntype Sep = Text where cut(value)\n\nfn main() {\n    print(\"{Sep.from(\"\")}\")\n}\n";
        Accepted(CheckText("type Sep = Text where value != \"\" and \"a,b\".split(value).length > 0\n\nfn main() {\n    print(\"{Sep.from(\"\")}\")\n}\n"));
        Accepted(CheckText(Cut.Replace("BODY", "p != \"\" and \"ab\".split(p).length > 0", StringComparison.Ordinal)));
        Diagnostic late = RejectedWith("type Sep = Text where \"a,b\".split(value).length > 0 and value != \"\"\n\nfn main() {\n    print(\"{Sep.from(\"\")}\")\n}\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("Add an earlier guard, as in 'value != \"\" and (", late.Message);
        Diagnostic helper = RejectedWith(Cut.Replace("BODY", "\"ab\".split(p).length > 0", StringComparison.Ordinal), DiagnosticCodes.RangeRuleCallMayStop);
        Check.Contains("cut could look for an empty text at line 2; add the guard p != \"\"", helper.Message);
        Diagnostic rule = RejectedWith("fn dash() -> Text {\n    return \"-\"\n}\n\ntype Pair = Text where value.split(dash()).length == 2\n\nfn main() {\n    let p: Pair = \"a-b\"\n    print(p)\n}\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("look for an empty text in .split() or .replace()", rule.Message);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Letter_cases_are_one_fixed_table_for_every_character(CancellationToken cancellationToken)
    {
        var table = new StringBuilder();
        int upper = 0;
        int lower = 0;
        for (int point = 0; point <= 0x10FFFF; point++)
        {
            if (point is >= 0xD800 and <= 0xDFFF)
            {
                continue;
            }

            int up = OnlyCharacter(AgniText.ToUpper(new Rune(point).ToString()), point);
            int down = OnlyCharacter(AgniText.ToLower(new Rune(point).ToString()), point);
            if (up == point && down == point)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(up, OnlyCharacter(AgniText.ToUpper(new Rune(up).ToString()), up), $"the capital of U+{point:X4} is its own capital");
            Check.Equal(down, OnlyCharacter(AgniText.ToLower(new Rune(down).ToString()), down), $"the small letter of U+{point:X4} is its own small letter");
            upper += up == point ? 0 : 1;
            lower += down == point ? 0 : 1;
            table.Append(CultureInfo.InvariantCulture, $"{point:X}:{up:X}:{down:X}\n");
        }

        Check.Equal(1505, upper, "characters with another capital");
        Check.Equal(1488, lower, "characters with another small letter");
        Check.Equal("7F9A18189C6FEC0162CD4EF625D3D549EA22B4090834B9AF856F31F614AFEE32", Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(table.ToString()))), "the whole table");
        return Task.CompletedTask;
    }

    private static int OnlyCharacter(string changed, int point)
    {
        Rune[] characters = [.. changed.EnumerateRunes()];
        Check.Equal(1, characters.Length, $"U+{point:X4} changes into one character");
        return characters[0].Value;
    }

    [Test]
    private static async Task Random_texts_agree_with_a_character_by_character_reading(CancellationToken cancellationToken)
    {
        var random = new Random(46);
        string[] alphabet = ["a", "b", ",", "\r", "\n", " ", "\u00E9", "\U0001F600", "\U0001F601"];
        string Any(int longest) => string.Concat(Enumerable.Range(0, random.Next(longest + 1)).Select(_ => alphabet[random.Next(alphabet.Length)]));
        for (int round = 0; round < 3000; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text = Any(12);
            string part = Any(2);
            string shown = $"text {Escaped(text)}, part {Escaped(part)}";
            Rune[] characters = [.. text.EnumerateRunes()];
            Rune[] wanted = [.. part.EnumerateRunes()];
            int place = Enumerable.Range(0, Math.Max(0, characters.Length - wanted.Length + 1))
                .FirstOrDefault(i => characters.AsSpan(i, wanted.Length).SequenceEqual(wanted), -1);
            Check.Equal((long)place, AgniText.PlaceOf(text, part), "find: " + shown);

            IReadOnlyList<string> lines = AgniText.LinesOf(text);
            Check.True(lines.All(static line => !line.Contains('\n', StringComparison.Ordinal)), "no line end stays in a line: " + shown);
            Check.Equal(text.Count(static c => c == '\n') + (text.Length > 0 && text[^1] != '\n' ? 1 : 0), lines.Count, "lines: " + shown);
            if (part.Length == 0)
            {
                continue;
            }

            IReadOnlyList<string> pieces = AgniText.Pieces(text, part);
            Check.Equal(text, string.Join(part, pieces), "join undoes split: " + shown);
            Check.True(pieces.Take(pieces.Count - 1).All(piece => !piece.Contains(part, StringComparison.Ordinal)), "no piece holds the separator: " + shown);
            string replaced = text.Replace(part, "<>", StringComparison.Ordinal);
            Check.Equal(string.Join("<>", pieces), replaced, "replace is split and join: " + shown);
            Check.True(AgniText.ReplacedLength(text, part, "<>") >= replaced.Length, "the size check counts enough: " + shown);
            Check.Equal((long)string.Join(part, pieces).Length, AgniText.JoinedLength(pieces, part), "joined length: " + shown);
        }

        string big = new('a', 100_000);
        Check.Equal(100_000L * 100_000L, AgniText.ReplacedLength(big, "a", big), "a result past the largest text is counted without building it");
        Check.Equal((50_000L * 2) + (49_999L * 100_000L), AgniText.JoinedLength([.. Enumerable.Repeat("ab", 50_000)], big), "the same for join");

        const string Big = """
            fn big() -> Text {
                var t = "a"
                var i = 0
                while i < 15 {
                    t = "{t}{t}"
                    i += 1
                }
                return t
            }
            """ + "\n";
        (string Name, string Source, string Place)[] rows =
        [
            ("join", """
                fn main() {
                    let t = big()
                    let parts = t.split("a")
                    print("{parts.join(t)}")
                }
                """, "13:5"),
            ("closure", """
                fn main() {
                    let t = big()
                    let change = fn() -> Text {
                        return t.replace("a", t)
                    }
                    print(change())
                }
                """, "13:9"),
            ("async", """
                async fn big_async() -> Text {
                    return big()
                }
                async fn main() {
                    let t = await big_async()
                    print(t.replace("a", t))
                }
                """, "15:5"),
            ("parallel", """
                async fn main() {
                    let t = big()
                    let (a, b) = await parallel { t.replace("a", t), t.length }
                    print("{a}{b}")
                }
                """, "12:35"),
        ];
        foreach ((string name, string source, string place) in rows)
        {
            using CodeGenKit kit = CodeGenKit.Open(name + "-size");
            ProgramFiles files = await kit.CompileOrFailAsync(Big + source, name + ".agni", cancellationToken).ConfigureAwait(false);
            const string Message = "Agni stopped the program: a text would grow past 1,073,741,791 UTF-16 code units, the largest text Agni can hold at ";
            foreach (bool symbols in new[] { true, false })
            {
                if (!symbols)
                {
                    File.Delete(files.PdbPath);
                }

                ProcessResult stopped = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
                Check.Equal(ProgramStop.ExitCode, stopped.ExitCode, name + ": exit code");
                Check.Equal(string.Empty, stopped.Output, name + ": standard output");
                Check.Equal(Message + name + ".agni:" + place + "\n", stopped.Error, name + (symbols ? " with symbols" : " without symbols"));
            }
        }
    }

    private static string Escaped(string text) => string.Concat(text.EnumerateRunes().Select(static r => $"\\u{{{r.Value:X}}}"));

    private const string Main = "fn main() {\n    print(\"ok\")\n}\n";

    [Test]
    private static Task Proofs_know_the_few_agreed_facts_and_nothing_wrong_is_proved(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Function, string Promise, bool Proved)[] rows =
        [
            ("trim never makes a text longer (T-9)", "fn clean(t: Text) -> Text\n    ensures result.length <= t.length\n{\n    return t.trim()\n}\n", "clean", "ensures result.length <= t.length", true),
            ("the same call gives the same answer", "fn clean(t: Text) -> Text\n    ensures result == t.trim()\n{\n    return t.trim()\n}\n", "clean", "ensures result == t.trim()", true),
            ("trim may make it shorter", "fn clean(t: Text) -> Text\n    ensures result.length == t.length\n{\n    return t.trim()\n}\n", "clean", "ensures result.length == t.length", false),
            ("a place from find is inside the text", "fn place(t: Text) -> Int\n    ensures result < t.length or result == -1\n{\n    return match t.find(\"=\") {\n        Some(i) => i\n        None => -1\n    }\n}\n", "place", "ensures result < t.length or result == -1", true),
            ("the found part ends inside the text", "fn after(t: Text) -> Int\n    ensures result <= t.length\n{\n    return match t.find(\"=>\") {\n        Some(i) => i + 2\n        None => 0\n    }\n}\n", "after", "ensures result <= t.length", true),
            ("the empty text can be found at the very end of nothing", "fn place(t: Text, p: Text) -> Int\n    ensures result < t.length or result == -1\n{\n    return match t.find(p) {\n        Some(i) => i\n        None => -1\n    }\n}\n", "place", "ensures result < t.length or result == -1", false),
            ("find may find nothing", "fn has(t: Text) -> Bool\n    ensures result\n{\n    return t.find(\"=\") != None\n}\n", "has", "ensures result", false),
            ("split gives at least one piece", "fn count(t: Text) -> Int\n    ensures result >= 1\n{\n    return t.split(\",\").length\n}\n", "count", "ensures result >= 1", true),
            ("split may give just one piece", "fn count(t: Text) -> Int\n    ensures result >= 2\n{\n    return t.split(\",\").length\n}\n", "count", "ensures result >= 2", false),
            ("lines may give none", "fn count(t: Text) -> Int\n    ensures result >= 1\n{\n    return t.lines().length\n}\n", "count", "ensures result >= 1", false),
            ("capital and small letters keep the length", "fn loud(t: Text) -> Text\n    ensures result.length == t.length\n{\n    return t.to_upper().to_lower()\n}\n", "loud", "ensures result.length == t.length", true),
            ("capital letters may change the text", "fn loud(t: Text) -> Text\n    ensures result == t\n{\n    return t.to_upper()\n}\n", "loud", "ensures result == t", false),
            ("replace may make a text longer", "fn wide(t: Text) -> Text\n    ensures result.length <= t.length\n{\n    return t.replace(\"a\", \"bb\")\n}\n", "wide", "ensures result.length <= t.length", false),
            ("two separators may give different pieces", "fn same(t: Text) -> Bool\n    ensures result\n{\n    return t.split(\",\") == t.split(\";\")\n}\n", "same", "ensures result", false),
            ("a changed variable is another text", "fn same(t: Text) -> Bool\n    ensures result\n{\n    var u = t\n    let first = u.trim()\n    u = \"{t}x\"\n    return first == u.trim()\n}\n", "same", "ensures result", false),
            ("split in a lemma does not show that a text is not empty", "lemma some(by: Text)\n    ensures by.length > 0\n{\n    let n = \"a\".split(by).length\n}\n", "some", "ensures by.length > 0", false),
            ("replace in a lemma does not show it either", "lemma some(by: Text)\n    ensures by.length > 0\n{\n    let n = \"a\".replace(by, \"b\").length\n}\n", "some", "ensures by.length > 0", false),
            ("split in a calc does not show it", "fn some(by: Text) -> Bool\n    ensures result\n{\n    calc { \"a\".split(by).length == \"a\".split(by).length }\n    return by.length > 0\n}\n", "some", "ensures result", false),
            ("split in a lemma argument does not show it", "lemma any(n: Int)\n    ensures n == n\n{\n}\n\nfn some(by: Text) -> Bool\n    ensures result\n{\n    any(\"a\".split(by).length)\n    return by.length > 0\n}\n", "some", "ensures result", false),
            ("a lemma that asks for a separator is proved", "lemma pieces(t: Text, by: Text)\n    requires by.length > 0\n    ensures t.split(by).length >= 1\n{\n}\n", "pieces", "ensures t.split(by).length >= 1", true),
            ("each item of a forall has its own answer", "fn same(xs: List<Text>, ys: List<Text>) -> Bool\n    requires xs.length == 2 and ys.length == 2\n    requires forall i in 0..2: xs[i] == ys[i].trim()\n    ensures result\n{\n    return xs[0] == xs[1]\n}\n", "same", "ensures result", false),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = ProvedKit.Verify(row.Source + "\n" + Main, cancellationToken);
                if (row.Proved)
                {
                    ProvedKit.IsProved(report, row.Function, row.Promise);
                    ProvedKit.EveryProofPassesTheKernel(report);
                }
                else
                {
                    ProvedKit.NotSure(report, row.Function, row.Promise, string.Empty);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException(row.Name + ": " + failure.Message, failure);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Verify_checks_that_the_text_to_look_for_is_never_empty(CancellationToken cancellationToken)
    {
        const string Source =
            "fn open_cut(t: Text, by: Text) -> Int {\n    return t.split(by).length\n}\n\n"
            + "fn guarded(t: Text, by: Text) -> Int {\n    if by.length == 0 {\n        return 0\n    }\n    return t.split(by).length\n}\n\n"
            + "fn promised(t: Text, by: Text) -> Text\n    requires by != \"\"\n{\n    return t.replace(by, \"\")\n}\n\n"
            + "fn main() {\n    print(\"{open_cut(\"a\", \"b\")}{guarded(\"a\", \"\")}{promised(\"a\", \"a\")}\")\n}\n\n"
            + "fn pieces(t: Text) -> Int\n    ensures result <= 2\n{\n    return t.split(\"aa\").length + t.length / 6\n}\n\n"
            + "fn swapped(t: Text) -> Int\n    ensures result <= 2\n{\n    return t.replace(\"aa\", \"b\").length / 6\n}\n";
        using CliKit kit = CliKit.Open("text-to-find");
        string path = await kit.WriteAsync("cut.agni", Source, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", path).ConfigureAwait(false);
        string output = string.Join(' ', result.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        foreach (string line in (string[])
        [
            "Broken open_cut '.split()' at line 2, column 14 never looks for an empty text its text to look for is empty when run with",
            "Proved guarded '.split()' at line 9, column 14 never looks for an empty text",
            "Proved promised '.replace()' at line 15, column 14 never looks for an empty text",
        ])
        {
            Check.Contains(line, output);
        }

        foreach (string call in (string[])["t.split(", "t.replace("])
        {
            Check.True(!output.Contains("= \"" + call, StringComparison.Ordinal), "the code of a call is never tried as an input: " + call);
        }
    }

    [Test]
    private static async Task The_guide_names_every_text_function(CancellationToken cancellationToken)
    {
        foreach ((string file, string[] entries) in (ValueTuple<string, string[]>[])
        [
            ("LANGUAGE.md", ["t.split(separator)", "t.lines()", "parts.join(separator)", "t.trim()", "t.find(part)", "t.replace(part, replacement)", "t.to_upper()", "t.to_lower()", "t.to_int()", "t.to_float()"]),
            ("ERRORS.md", ["AGNI2052", "the text to look for is empty"]),
            ("PROOF-MESSAGES.md", [Limits.TextToFind]),
        ])
        {
            string text = await File.ReadAllTextAsync(Path.Combine(Repo.Root, "skills", "agni", file), cancellationToken).ConfigureAwait(false);
            foreach (string entry in entries)
            {
                Check.True(text.Contains(entry, StringComparison.Ordinal), file + " should cover " + entry);
            }
        }
    }
}
