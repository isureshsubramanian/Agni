using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Emit;
using Agni.Runtime;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.FloatText;

internal static class TextLibraryRunTests
{
    private const string FloatProgram =
        "type Real = Float where value.is_finite()\n\n"
        + "fn real(x: Float) -> Real\n    requires x.is_finite()\n    ensures result.is_finite()\n{\n    let checked: Real = x\n    return checked\n}\n\n"
        + "fn finite_loop(x: Float) -> Bool {\n    var again = true\n    while again\n        invariant x.is_finite()\n    {\n        again = false\n    }\n    return x.is_finite()\n}\n\n";

    private const string Values =
        "    let plain = \"hello\"\n"
        + "    let accent = \"h\\u{E9}llo\"\n"
        + "    let combining = \"e\\u{301}\"\n"
        + "    let emoji = \"a\\u{1F600}b\"\n"
        + "    let empty = \"\"\n"
        + "    let nan = 0.0 / 0.0\n"
        + "    let name = \"\\u{1F600}x\"\n";

    private static readonly (string Label, string Expression, string Expected)[] Runs =
    [
        ("finite values in requires, ensures, type rule and invariant", "{finite_loop(real(-0.0))}", "true"),
        ("NaN in an ordinary expression", "{(0.0 / 0.0).is_nan()} {(0.0 / 0.0).is_finite()}", "true false"),
        ("record equality compares decimal fields", "{Boxed(x: nan) == Boxed(x: nan)} {Boxed(x: -0.0) == Boxed(x: 0.0)}", "false true"),
        ("a one-item NaN list is not sorted (D-479)", "{is_sorted([nan])}", "false"),
        ("a list with an adjacent NaN is unsorted", "{is_sorted([0.0, nan])} {is_sorted([nan, 0.0])}", "false false"),
        ("text lists sort by code point", "{is_sorted([\"\\u{FFFF}\", \"\\u{1F600}\"])} {is_sorted([\"b\", \"a\"])}", "true false"),
        ("same decimal items include both signed zeros as equal", "{same_items([2.0, -0.0], [0.0, 2.0])}", "true"),
        ("same text items count duplicates", "{same_items([\"a\", \"b\", \"a\"], [\"a\", \"a\", \"b\"])} {same_items([\"a\", \"b\"], [\"b\", \"b\"])}", "true false"),
        ("round midpoints away from zero", "{(2.5).round()} {(-2.5).round()}", "3 -3"),
        ("round the smallest Int", "{(-9223372036854775808.0).round()}", "-9223372036854775808"),
        ("length of plain text", "{plain.length}", "5"),
        ("an accented letter written as one character counts 1", "{accent.length}", "5"),
        ("e plus a combining accent counts 2", "{combining.length}", "2"),
        ("an emoji counts 1", "{emoji.length}", "3"),
        ("empty text has length 0", "{empty.length}", "0"),
        ("raw source text received from a host is repaired", "{\"a\uD800b\uDC00\"}", "a\uFFFDb\uFFFD"),
        ("a written emoji alone", "{\"\\u{1F600}\".length}", "1"),
        ("a part in the middle", "[{plain[1..3]}]", "[el]"),
        ("a part that is one accented letter", "[{accent[1..2]}]", "[\u00E9]"),
        ("one character that is a combining accent", "[{combining[1]}]", "[\u0301]"),
        ("one character that is an emoji", "[{emoji[1]}]", "[\U0001F600]"),
        ("a part that starts with an emoji", "[{emoji[1..3]}]", "[\U0001F600b]"),
        ("an empty part at the start", "[{emoji[0..0]}]", "[]"),
        ("an empty part at the end", "[{plain[5..5]}]", "[]"),
        ("the whole text as a part", "[{plain[0..plain.length]}]", "[hello]"),
        ("the only part of empty text", "[{empty[0..0]}]", "[]"),
        ("the last character", "[{accent[4]}]", "[o]"),
        ("a part of a part", "[{plain[1..4][1]}]", "[l]"),
        ("contains in the middle", "{plain.contains(\"ell\")}", "true"),
        ("contains an accented letter", "{accent.contains(\"\\u{E9}\")}", "true"),
        ("e is a character of e plus an accent", "{combining.contains(\"e\")}", "true"),
        ("no match across the forms of an accented letter", "{\"\\u{E9}\".contains(\"e\")} {\"\\u{E9}\" == \"e\\u{301}\"}", "false false"),
        ("contains an emoji and what follows", "{emoji.contains(\"\\u{1F600}b\")}", "true"),
        ("every text contains the empty text", "{empty.contains(\"\")} {plain.contains(\"\")}", "true true"),
        ("empty text contains nothing else", "{empty.contains(\"a\")}", "false"),
        ("starts with the empty text and not a longer one", "{plain.starts_with(\"\")} {plain.starts_with(\"hello!\")} {plain.starts_with(\"hello\")}", "true false true"),
        ("starts with an emoji", "{emoji.starts_with(\"a\\u{1F600}\")} {emoji.starts_with(\"\\u{1F600}\")}", "true false"),
        ("ends with", "{accent.ends_with(\"llo\")} {combining.ends_with(\"\\u{301}\")} {emoji.ends_with(\"b\")} {emoji.ends_with(\"ab\")} {empty.ends_with(\"\")}", "true true true false true"),
        ("one character compared with a written text", "{plain[0] == \"h\"} {plain[0] == \"H\"}", "true false"),
        ("two parts joined give the text back", "{\"{plain[0..2]}{plain[2..plain.length]}\" == plain}", "true"),
        ("length of a joined text", "{\"Hello, {name}\".length}", "9"),
        ("a part in compare_text", "{compare_text(plain[0..1], \"h\")} {compare_text(emoji[1], \"\\u{FFFF}\")}", "0 1"),
        ("no letter case rules", "{\"\\u{130}\".contains(\"i\")} {\"I\".starts_with(\"\\u{131}\")} {\"stra\\u{DF}e\".ends_with(\"sse\")} {\"\\u{DF}\".length}", "false false false 1"),
    ];

    [Test]
    private static async Task Text_and_Float_methods_match_in_the_interpreter_and_compiled_code(CancellationToken cancellationToken)
    {
        string source = "record Boxed { x: Float }\n\n" + FloatProgram + "fn main() {\n" + Values + string.Concat(Runs.Select(r => "    print(\"" + r.Expression + "\")\n")) + "}\n";
        string expected = string.Concat(Runs.Select(r => r.Expected + "\n"));
        CoreKit.Run interpreted = await CoreKit.RunAsync(source, cancellationToken, path: "f25textruns.agni").ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        string[] lines = interpreted.Output.Split('\n');
        for (int i = 0; i < Runs.Length; i++)
        {
            Check.Equal(Runs[i].Expected, i < lines.Length ? lines[i] : "(no line)", Runs[i].Label + " (interpreter)");
        }

        await BehaviourKit.SameAsInterpreterAsync("f25textruns", source, expected, 0, null, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Text_indexing_and_Float_checks_stop_with_the_same_message(CancellationToken cancellationToken)
    {
        foreach ((string label, string name, string source, string output, string stop) in (ValueTuple<string, string, string, string, string>[])
        [
            (
                "an infinite argument fails the finite precondition",
                "f25floatrequires",
                FloatProgram + "fn main() {\n    print(\"{real(1.0 / 0.0)}\")\n}\n",
                string.Empty,
                "Agni stopped the program: the caller broke the promise requires x.is_finite() of real at f25floatrequires.agni:22:13"
            ),
            (
                "a finite result fails the NaN postcondition",
                "f25floatensures",
                "fn nan() -> Float\n    ensures result.is_nan()\n{\n    return 1.0\n}\n\nfn main() {\n    print(\"{nan()}\")\n}\n",
                string.Empty,
                "Agni stopped the program: nan broke its promise ensures result.is_nan() at f25floatensures.agni:4:5"
            ),
            (
                "NaN fails the finite type rule",
                "f25floatrule",
                "type Real = Float where value.is_finite()\n\nfn main() {\n    let x = 0.0 / 0.0\n    let r: Real = x\n    print(\"{r}\")\n}\n",
                string.Empty,
                "Agni stopped the program: a value does not fit Real where value.is_finite() at f25floatrule.agni:5:19"
            ),
            (
                "infinity fails the finite invariant",
                "f25floatinvariant",
                FloatProgram + "fn main() {\n    print(\"{finite_loop(-1.0 / 0.0)}\")\n}\n",
                string.Empty,
                "Agni stopped the program: a loop in finite_loop broke its promise invariant x.is_finite() at f25floatinvariant.agni:14:9"
            ),
            (
                "rounding a large Float argument stops the program",
                "f25roundoverflow",
                "fn rounded(x: Float) -> Int {\n    return x.round()\n}\n\nfn main() {\n    print(\"{rounded(1.0e300)}\")\n}\n",
                string.Empty,
                "Agni stopped the program: decimal does not fit in a whole number in (1.0e300).round() at f25roundoverflow.agni:2:14"
            ),
            (
                "a part of empty text",
                "f25head",
                "fn head(t: Text) -> Text {\n    return t[0..3]\n}\n\nfn main() {\n    print(head(\"abc\"))\n    print(head(\"\"))\n}\n",
                "abc\n",
                "Agni stopped the program: text index out of range in t[0..3] (a text of 0 characters, range 0..3) at f25head.agni:2:13"
            ),
            (
                "one character just past the end",
                "f25atend",
                "fn main() {\n    let t = \"ab\"\n    print(t[1])\n    print(t[2])\n}\n",
                "b\n",
                "Agni stopped the program: text index out of range in t[2] (a text of 2 characters, index 2) at f25atend.agni:4:12"
            ),
            (
                "a negative position",
                "f25negative",
                "fn main() {\n    let t = \"ab\"\n    let i = 0 - 1\n    print(t[i])\n}\n",
                string.Empty,
                "Agni stopped the program: text index out of range in t[i] (a text of 2 characters, index -1) at f25negative.agni:4:12"
            ),
            (
                "a part whose end is before its start",
                "f25backwards",
                "fn main() {\n    let t = \"abc\"\n    let a = 2\n    print(\"[{t[a..a]}]\")\n    print(t[a..1])\n}\n",
                "[]\n",
                "Agni stopped the program: text index out of range in t[a..1] (a text of 3 characters, range 2..1) at f25backwards.agni:5:12"
            ),
            (
                "emoji count as one character, so four UTF-16 units are only two characters",
                "f25emojiend",
                "fn main() {\n    let e = \"\\u{1F600}\\u{1F601}\"\n    print(e[0..2])\n    print(e[0..3])\n}\n",
                "\U0001F600\U0001F601\n",
                "Agni stopped the program: text index out of range in e[0..3] (a text of 2 characters, range 0..3) at f25emojiend.agni:4:12"
            ),
            (
                "the message rebuilds the expression on one line in standard spacing",
                "f25spacing",
                "fn main() {\n    let t = \"abc\"\n    let n = 9\n    print(t[1  ..  n])\n}\n",
                string.Empty,
                "Agni stopped the program: text index out of range in t[1..n] (a text of 3 characters, range 1..9) at f25spacing.agni:4:12"
            ),
            (
                "a part inside a promise stops at the promise",
                "f25promise",
                "fn first(t: Text) -> Text\n    ensures result == t[0..1]\n{\n    return t[0..1]\n}\n\nfn main() {\n    print(first(\"xy\"))\n    print(first(\"\"))\n}\n",
                "x\n",
                "Agni stopped the program: text index out of range in t[0..1] (a text of 0 characters, range 0..1) at f25promise.agni:4:13"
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

    private static string Public(string declaration) => new string('/', 2) + " Reads text from the caller.\n" + declaration;

    private static readonly string CallSource =
        Public("pub fn size(t: Text) -> Int {\n    return t.length\n}\n\n")
        + Public("pub fn part(t: Text, a: Int, b: Int) -> Text {\n    return t[a..b]\n}\n\n")
        + Public("pub fn one(t: Text, i: Int) -> Text {\n    return t[i]\n}\n\n")
        + Public("pub fn has(t: Text, p: Text) -> Bool {\n    return t.contains(p)\n}\n\n")
        + Public("pub fn starts(t: Text, p: Text) -> Bool {\n    return t.starts_with(p)\n}\n\n")
        + Public("pub fn ends(t: Text, p: Text) -> Bool {\n    return t.ends_with(p)\n}\n\n")
        + Public("pub fn join(a: Text, b: Text) -> Text {\n    return \"{a}{b}\"\n}\n\n")
        + Public("pub fn joined_length(a: Text, b: Text) -> Int {\n    return join(a, b).length\n}\n\n")
        + Public("pub fn callback(make: fn() -> Text) -> Text {\n    return make()\n}\n\n")
        + "fn echo(t: Text) -> Text {\n    return t\n}\n\n"
        + Public("pub fn maker() -> fn(Text) -> Text {\n    return echo\n}\n\n")
        + "fn generic_echo<T>(sample: T) -> fn(T) -> T {\n    let _ = sample\n    return fn(t: T) -> T { t }\n}\n\n"
        + Public("pub fn generic_maker() -> fn(Text) -> Text {\n    return generic_echo(\"\")\n}\n\n")
        + "pub record Box {\n    items: List<Text>\n}\n\n"
        + Public("pub fn unpack(box: Box) -> Text {\n    return box.items[0]\n}\n\n")
        + Public("pub fn is_nan(x: Float) -> Bool {\n    return x.is_nan()\n}\n\n")
        + Public("pub fn is_finite(x: Float) -> Bool {\n    return x.is_finite()\n}\n\n")
        + "fn main() {\n    print(\"{size(\"a\")}\")\n}\n";

    private static readonly (string Label, string Function, object[] Arguments, object Expected)[] Calls =
    [
        ("NaN is_nan", "is_nan", [double.NaN], true),
        ("NaN is_finite", "is_finite", [double.NaN], false),
        ("positive infinity is_nan", "is_nan", [double.PositiveInfinity], false),
        ("positive infinity is_finite", "is_finite", [double.PositiveInfinity], false),
        ("negative infinity is_nan", "is_nan", [double.NegativeInfinity], false),
        ("negative infinity is_finite", "is_finite", [double.NegativeInfinity], false),
        ("positive zero is_nan", "is_nan", [0.0], false),
        ("positive zero is_finite", "is_finite", [0.0], true),
        ("negative zero is_nan", "is_nan", [-0.0], false),
        ("negative zero is_finite", "is_finite", [-0.0], true),
        ("largest double is_nan", "is_nan", [double.MaxValue], false),
        ("largest double is_finite", "is_finite", [double.MaxValue], true),
        ("most negative double is_nan", "is_nan", [double.MinValue], false),
        ("most negative double is_finite", "is_finite", [double.MinValue], true),
        ("smallest positive double is_nan", "is_nan", [double.Epsilon], false),
        ("smallest positive double is_finite", "is_finite", [double.Epsilon], true),
        ("negative subnormal is_nan", "is_nan", [-double.Epsilon], false),
        ("negative subnormal is_finite", "is_finite", [-double.Epsilon], true),
        ("a high surrogate is replaced", "size", ["\uD800"], 1L),
        ("a low surrogate between letters is replaced", "size", ["a\uDC00b"], 3L),
        ("a low then a high surrogate are two characters", "size", ["\uDC00\uD800"], 2L),
        ("a pair then a lone half", "size", ["\uD83D\uDE00\uD83D"], 2L),
        ("a part that is the lone half after a pair", "part", ["\uD83D\uDE00\uD83D", 1L, 2L], "\uFFFD"),
        ("a part that is a lone low surrogate", "part", ["x\uDC00", 1L, 2L], "\uFFFD"),
        ("one character that is a lone half", "one", ["\uDC00\uD800", 1L], "\uFFFD"),
        ("an emoji does not contain its own low half", "has", ["\uD83D\uDE00", "\uDE00"], false),
        ("an emoji does not contain its own high half", "has", ["\uD83D\uDE00", "\uD83D"], false),
        ("a lone low half after a pair is found", "has", ["\uD83D\uDE00\uDE00", "\uDE00"], true),
        ("a lone low half after a letter is found", "has", ["a\uDE00", "\uDE00"], true),
        ("an emoji does not start with its high half", "starts", ["\uD83D\uDE00", "\uD83D"], false),
        ("a lone half starts with itself", "starts", ["\uD800", "\uD800"], true),
        ("an emoji does not end with its low half", "ends", ["\uD83D\uDE00", "\uDE00"], false),
        ("a repaired low half matches the replacement character", "ends", ["x\uDE00", "\uFFFD"], true),
        ("an isolated high half is replaced", "one", ["\uD83D", 0L], "\uFFFD"),
        ("an isolated low half is replaced", "one", ["\uDE00", 0L], "\uFFFD"),
        ("joining halves from different arguments keeps both replacements", "join", ["\uD83D", "\uDE00"], "\uFFFD\uFFFD"),
        ("the joined length is the sum of the argument lengths", "joined_length", ["\uD83D", "\uDE00"], 2L),
        ("a host callback result is repaired", "callback", [new Func<string>(static () => "\uD83D")], "\uFFFD"),
    ];

    [Test]
    private static async Task Text_and_Float_values_from_dotnet_work_in_both_runs(CancellationToken cancellationToken)
    {
        foreach ((string label, string function, object[] arguments, object expected) in Calls)
        {
            CoreRunResult interpreted = await CoreKit.CallAsync(CallSource, function, arguments, cancellationToken).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Finished, interpreted.Outcome, label + " (interpreter outcome). " + interpreted.StopMessage);
            Check.Equal(expected, interpreted.Value, label + " (interpreter)");
        }

        var interpretedBox = new CoreDataValue("Box", "Box", [System.Collections.Immutable.ImmutableList.Create<object?>("\uDE00")]);
        CoreRunResult unpacked = await CoreKit.CallAsync(CallSource, "unpack", [interpretedBox], cancellationToken).ConfigureAwait(false);
        Check.Equal("\uFFFD", unpacked.Value, "interpreter repairs text in a list in a record");

        const string Name = "f25lone";
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await kit.CompileOrFailAsync(CallSource, Name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Type type = context.LoadFromStream(stream).GetType(Name) ?? throw new CheckFailedException("the program has no class " + Name);
            foreach ((string label, string function, object[] arguments, object expected) in Calls)
            {
                MethodInfo method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
                    ?? throw new CheckFailedException("the program has no method " + function);
                Check.Equal(expected, method.Invoke(null, arguments), label + " (compiled)");
            }
            foreach (string factory in (string[])["maker", "generic_maker"])
            {
                var echo = (Func<string, string>)type.GetMethod(factory)!.Invoke(null, null)!;
                Check.Equal("\uFFFD", echo("\uD83D"), factory + " repairs callback arguments from C#");
            }

            var items = new AgniList<string>(1).Add("\uDE00");
            object box = type.GetNestedType("Box")!.GetConstructors().Single().Invoke([items]);
            Check.Equal("\uFFFD", type.GetMethod("unpack")!.Invoke(null, [box]), "compiled repairs text in a list in a record");
            Check.Equal("\uDE00", items.ItemAt(0), "repair preserves the caller's list");
        }
        finally
        {
            context.Unload();
        }
    }

    [Test]
    private static async Task Text_functions_follow_no_language_rules(CancellationToken cancellationToken)
    {
        Check.True(AppContext.TryGetSwitch("System.Globalization.Invariant", out bool invariant) && invariant, "the tests run in .NET's invariant mode, as built programs do");
        foreach ((string label, bool actual, bool expected) in (ValueTuple<string, bool, bool>[])
        [
            ("dotted capital I does not contain i", AgniText.Contains("\u0130stanbul", "i"), false),
            ("i does not start with dotted capital I", AgniText.StartsWith("istanbul", "\u0130"), false),
            ("dotless i does not end with I", AgniText.EndsWith("kapi\u0131", "I"), false),
            ("sharp s does not contain ss", AgniText.Contains("stra\u00DFe", "ss"), false),
            ("e plus an accent does not start with the one-character form", AgniText.StartsWith("e\u0301t\u00E9", "\u00E9"), false),
            ("a soft hyphen is a character like any other", AgniText.Contains("ab", "a\u00ADb"), false),
        ])
        {
            Check.Equal(expected, actual, label);
        }

        CoreKit.Run run = await CoreKit.RunAsync(
            "fn main() {\n    let city = \"\\u{130}stanbul\"\n    print(\"{city.contains(\"i\")} {city.starts_with(\"I\")} {city.length} {city[0] == \"I\"} {\"kap\\u{131}\".ends_with(\"i\")}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("false false 8 false false\n", run.Output, "the interpreter");
    }
}
