using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.Functions;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.FloatText;

internal static class TextLibraryCheckTests
{
    [Test]
    private static Task Text_and_Float_methods_have_their_types_and_misuse_is_refused(CancellationToken cancellationToken)
    {
        Accepted(CheckText(
            "type Name = Text where value.length > 0 and not value.contains(\" \")\n\n"
            + "fn file_name(t: Text) -> Text\n    requires t.ends_with(\".txt\") and t.length >= 4\n    ensures result.length == t.length - 4\n{\n    return t[0..t.length - 4]\n}\n\n"
            + "fn initial(n: Name) -> Text {\n    let first: Text = n[0]\n    let size: Int = n.length\n    let ok: Bool = n.starts_with(prefix: first) and n.ends_with(suffix: \"\") and n.contains(part: n[0..size])\n    return if ok { first } else { \"\" }\n}\n\n"
            + "fn main() {\n    print(file_name(\"a.txt\"))\n}\n"));

        cancellationToken.ThrowIfCancellationRequested();
        foreach ((string label, string body, DiagnosticCodeInfo code, string message) in (ValueTuple<string, string, DiagnosticCodeInfo, string>[])
        [
            ("surrogate high half escape", "let n = \"\\u{D800}\"", DiagnosticCodes.BadCharacterEscape, "'\\u{D800}' does not name a character"),
            ("surrogate low half escape", "let n = \"\\u{DFFF}\"", DiagnosticCodes.BadCharacterEscape, "'\\u{DFFF}' does not name a character"),
            ("length with brackets", "let n = t.length()", DiagnosticCodes.NotAFunction, "'length' is the number of characters, read without brackets: 't.length'."),
            ("a misspelt name", "let n = t.lenght", DiagnosticCodes.UnknownField, "A Text has nothing named 'lenght'. It has 'length', 'contains(part)', 'starts_with(prefix)', 'ends_with(suffix)', 'find(part)', 'split(separator)', 'lines()', 'trim()', 'replace(part, replacement)', 'to_upper()', 'to_lower()', 'to_int()' and 'to_float()', and a part is read with 't[a..b]' or 't[i]'."),
            ("a function read without brackets", "let n = t.contains", DiagnosticCodes.UnknownField, "'contains' is a function of a Text; call it with brackets: '.contains(...)'."),
            ("a number where a text is needed", "let n = t.contains(5)", DiagnosticCodes.TypeMismatch, "Parameter 'part' of 'contains' is Text, but this is Int."),
            ("a text as a position", "let n = t[\"a\"]", DiagnosticCodes.TypeMismatch, "A position in a text is an Int, but this is Text."),
            ("a Bool as the start of a part", "let n = t[true..2]", DiagnosticCodes.TypeMismatch, "The ends of a range are Int, but this is Bool."),
            ("the wrong label", "let n = t.starts_with(suffix: \"a\")", DiagnosticCodes.ArgumentNameMismatch, "This argument is labelled 'suffix', but the parameter of 'starts_with' in this position is 'prefix'."),
            ("two arguments", "let n = t.ends_with(\"a\", \"b\")", DiagnosticCodes.WrongArgumentCount, "'ends_with' takes 1 argument (suffix: Text), but this call gives 2."),
            ("a function Agni does not have yet", "let n = t.reverse()", DiagnosticCodes.UnknownName, "A Text has no function 'reverse'. It has 'length'"),
            ("Float method with an argument", "let x: Float = 1.0\n    let n = x.is_nan(1)", DiagnosticCodes.WrongArgumentCount, "'.is_nan()' takes no arguments, but this call gives 1."),
            ("Float method on an Int", "let x: Int = 1\n    let n = x.is_finite()", DiagnosticCodes.TypeMismatch, "'.is_finite()' works on Float; this value is Int."),
        ])
        {
            Diagnostic found = BodyRejectedWith("    let t = \"abc\"\n    " + body + "\n    print(\"{n}\")", code);
            Check.True(found.Message.StartsWith(message, StringComparison.Ordinal), $"{label}: the message starts with \"{message}\", but it is \"{found.Message}\"");
        }

        Diagnostic rule = RejectedWith("type Code = Text where value[0] == \"A\"\n\nfn main() {\n    let c: Code = \"Ab\"\n    print(c)\n}\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("could go past the end of a text when reading a character or a part, and stop the program; use starts_with, ends_with or contains, which never stop.", rule.Message);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Written_texts_become_balanced_trees_of_code_points(CancellationToken cancellationToken)
    {
        foreach ((string label, string text, string term, int depth) in (ValueTuple<string, string, string, int>[])
        [
            ("the empty text is 0", "", "0", 1),
            ("one character", "h", "(tone 104)", 2),
            ("two characters", "hi", "(tcat (tone 104) (tone 105))", 3),
            ("three characters split in the middle", "abc", "(tcat (tone 97) (tcat (tone 98) (tone 99)))", 4),
            ("an emoji is one code point", "\U0001F600", "(tone 128512)", 2),
            ("an accent written apart is two code points", "e\u0301", "(tcat (tone 101) (tone 769))", 3),
            ("a lone surrogate counts as one, as at run time", "a\uD800", "(tcat (tone 97) (tone 55296))", 3),
            ("a long text keeps its depth near log2 of its length", new string('x', 1000), string.Empty, 12),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            Term tree = TextHeads.Tree(TextHeads.CodePoints(text));
            if (term.Length > 0)
            {
                Check.Equal(term, tree.Text, label);
            }

            Check.Equal(depth, TextHeads.Depth(tree), label + ": depth");
            Check.Equal(AgniText.Length(text), (long)TextHeads.CodePoints(text).Count, label + ": length agrees with the run-time length");
        }

        return Task.CompletedTask;
    }

    private const string FloatPromises =
        "fn finite(x: Float) -> Float\n    requires x.is_finite()\n    ensures not result.is_nan()\n{\n    return x\n}\n\n"
        + "fn tautology(x: Float) -> Bool\n    ensures true or x.is_nan()\n{\n    return true\n}\n\n"
        + "fn wrong(x: Float) -> Float\n    ensures result.is_nan()\n{\n    return x\n}\n\n"
        + "fn check_loop(x: Float) {\n    var again = true\n    while again\n        invariant x.is_finite()\n    {\n        again = false\n    }\n}\n\n"
        + "fn main() {\n    check_loop(1.0)\n    let x = finite(1.0 / 0.0)\n    print(\"{x} {tautology(x)} {wrong(x)}\")\n}\n";

    [Test]
    private static async Task Promises_with_text_and_Float_methods_report_supported_proofs(CancellationToken cancellationToken)
    {
        CheckProofCases(
        [
            new(
                "Float classification promises are proved from the bit pattern classes, and a wrong one is never Proved",
                FloatPromises,
                [
                    new("finite", "requires x.is_finite()", string.Empty),
                    new("finite", "ensures not result.is_nan()"),
                    new("tautology", "ensures true or x.is_nan()"),
                    new("wrong", "ensures result.is_nan()", string.Empty),
                ],
                Replay: true),
            new(
                "empty text length and a prefix shared by two call literals are proved",
                """
                fn empty() -> Int
                    ensures result == 0
                {
                    return "".length
                }

                fn accept(t: Text)
                    requires t.starts_with("ab")
                {}

                fn use_literals() {
                    accept("ab")
                    accept("abcd")
                }
                """,
                [new("empty", "ensures result == 0"), new("accept", "requires t.starts_with(\"ab\")")],
                Replay: true),
            new(
                "a part out of range in a promise is not Proved even when the rest is always true",
                "fn f(t: Text) -> Bool\n    ensures (t[0..5] == \"a\") or true\n{\n    return true\n}\n\n"
                + "fn g(t: Text) -> Int\n    ensures t[0] == t[0] or true\n{\n    return 1\n}\n\n"
                + "fn main() {\n    print(\"{f(\"abcdef\")} {g(\"a\")}\")\n}\n",
                [new("f", "ensures (t[0..5] == \"a\") or true", string.Empty), new("g", "ensures t[0] == t[0] or true", string.Empty)]),
            new(
                "the text samples of the plan are Proved and the kernel accepts every certificate",
                "fn join(a: Text, b: Text) -> Text\n    ensures result.length == a.length + b.length\n{\n    return \"{a}{b}\"\n}\n\n"
                + "fn greet(name: Text) -> Text\n    ensures result.starts_with(\"Hello, \") and result.length == name.length + 7\n{\n    return \"Hello, {name}\"\n}\n\n"
                + "fn first_part(t: Text, n: Int) -> Text\n    requires n >= 0 and n <= t.length\n    ensures result.length == n and t.starts_with(result)\n{\n    return t[0..n]\n}\n\n"
                + "fn rejoin(t: Text, n: Int) -> Text\n    requires n >= 0 and n <= t.length\n    ensures result == t\n{\n    return \"{t[0..n]}{t[n..t.length]}\"\n}\n\n"
                + "fn with_suffix(t: Text) -> Text\n    ensures result.ends_with(\".txt\") and result.length == t.length + 4\n{\n    return \"{t}.txt\"\n}\n\n"
                + "fn bracket(t: Text) -> Text\n    ensures result.contains(t)\n{\n    return \"[{t}]\"\n}\n\n"
                + "fn same_order(a: Text, b: Text) -> Int\n    requires a == b\n    ensures result == 0\n{\n    return compare_text(a, b)\n}\n\n"
                + "fn first_word(ws: List<Text>) -> Text\n    requires ws.length > 0 and is_sorted(ws)\n    ensures forall w in ws: compare_text(result, w) <= 0\n{\n    return ws[0]\n}\n\n"
                + "fn smile() -> Int\n    ensures result == 1\n{\n    return \"\\u{1F600}\".length\n}\n\n"
                + "fn initial(name: Text) -> Text\n    requires name.length > 0\n    ensures result.length == 1 and name.starts_with(result)\n{\n    return name[0]\n}\n\n"
                + "fn main() {\n    print(\"{join(\"a\", \"b\")} {greet(\"a\")} {first_part(\"ab\", 1)} {rejoin(\"ab\", 1)} {with_suffix(\"a\")} {bracket(\"a\")} {same_order(\"a\", \"a\")} {first_word([\"a\"])} {smile()} {initial(\"a\")}\")\n}\n",
                [
                    new("join", "ensures result.length == a.length + b.length"),
                    new("greet", "ensures result.starts_with(\"Hello, \") and result.length == name.length + 7"),
                    new("first_part", "ensures result.length == n and t.starts_with(result)"),
                    new("rejoin", "ensures result == t"),
                    new("with_suffix", "ensures result.ends_with(\".txt\") and result.length == t.length + 4"),
                    new("bracket", "ensures result.contains(t)"),
                    new("same_order", "ensures result == 0"),
                    new("first_word", "ensures forall w in ws: compare_text(result, w) <= 0"),
                    new("smile", "ensures result == 1"),
                    new("initial", "ensures result.length == 1 and name.starts_with(result)"),
                ],
                Replay: true),
            new(
                "wrong text promises and honest limits are never Proved",
                "fn join_bad(a: Text, b: Text) -> Text\n    ensures result.length == a.length + b.length\n{\n    return \"{a} {b}\"\n}\n\n"
                + "fn starts(t: Text) -> Bool\n    ensures result\n{\n    return t.starts_with(\"a\")\n}\n\n"
                + "fn order(a: Text, b: Text) -> Int\n    ensures result <= 0\n{\n    return compare_text(a, b)\n}\n\n"
                + "fn holds(a: Text, b: Text) -> Text\n    ensures result.contains(b)\n{\n    return \"{a}\"\n}\n\n"
                + "fn accent() -> Bool\n    ensures result\n{\n    return \"\\u{E9}\" == \"e\\u{301}\"\n}\n\n"
                + "fn bad(t: Text) -> Int\n    ensures result == 2\n{\n    return \"\\u{1F600}\".length\n}\n\n"
                + "fn digits(n: Int) -> Bool\n    ensures \"{n}\".length <= 20\n{\n    return true\n}\n\n"
                + "fn main() {\n    print(\"{join_bad(\"a\", \"b\")} {starts(\"a\")} {order(\"a\", \"b\")} {holds(\"a\", \"a\")} {accent()} {digits(1)}\")\n}\n",
                [
                    new("join_bad", "ensures result.length == a.length + b.length", string.Empty),
                    new("starts", "ensures result", string.Empty),
                    new("order", "ensures result <= 0", string.Empty),
                    new("holds", "ensures result.contains(b)", string.Empty),
                    new("accent", "ensures result", string.Empty),
                    new("bad", "ensures result == 2", string.Empty),
                    new("digits", "ensures \"{n}\".length <= 20", Limits.DecimalsAndText),
                ]),
            new(
                "equal texts are equal codes, so promises that need only that are Proved",
                "fn either(sku: Text) -> Bool\n    ensures result\n{\n    return sku == \"BOLT\" or sku != \"BOLT\"\n}\n\n"
                + "fn pick(b: Bool, x: Text) -> Text\n    ensures result == x or result == \"none\"\n{\n    if b {\n        return x\n    }\n    return \"none\"\n}\n\n"
                + "fn joined(a: Text, b: Text) -> Text\n    ensures result == \"{a}-{b}\"\n{\n    let dash = \"-\"\n    return \"{a}{dash}{b}\"\n}\n\n"
                + "fn long_one(t: Text) -> Bool\n    ensures result == (t == \"" + new string('a', 2000) + "\")\n{\n    return t == \"" + new string('a', 2000) + "\"\n}\n\n"
                + "fn main() {\n    print(\"{either(\"a\")} {pick(true, \"b\")} {joined(\"a\", \"b\")} {long_one(\"a\")}\")\n}\n",
                [
                    new("either", "ensures result"),
                    new("pick", "ensures result == x or result == \"none\""),
                    new("joined", "ensures result == \"{a}-{b}\""),
                    new("long_one", "ensures result == (t == \"" + new string('a', 2000) + "\")"),
                ],
                Replay: true),
            new(
                "a part read with ends known from requires needs no extra fact, and the same part twice is the same text",
                "fn part(t: Text, n: Int) -> Bool\n    requires n >= 0 and n <= t.length\n    ensures t[0..n] == t[0..n] and t[0..n].length == t[0..n].length\n{\n    return true\n}\n\n"
                + "fn main() {\n    print(\"{part(\"ab\", 1)}\")\n}\n",
                [new("part", "ensures t[0..n] == t[0..n] and t[0..n].length == t[0..n].length")],
                Replay: true),
            new(
                "a promise that holds whatever the text functions give is Proved",
                "fn k(t: Text) -> Bool\n    ensures result or not result\n{\n    return t.contains(\"a\")\n}\n\nfn main() {\n    print(\"{k(\"a\")}\")\n}\n",
                [new("k", "ensures result or not result")]),
        ],
        cancellationToken);
        VerificationReport replayed = await Counterexamples.VerifyAsync(CoreKit.Lower(FloatPromises, "f25floatproofs.agni"), runMain: true, cancellationToken).ConfigureAwait(false);
        Check.True(replayed.Promises.Single(p => p.Function == "finite" && p.Promise.Text == "requires x.is_finite()").IsBroken, "the call with an infinity breaks requires x.is_finite() when main is run");
        Check.True(replayed.Promises.Single(p => p.Function == "wrong").Proved is false, "ensures result.is_nan() is never Proved after replay");
        LoopVerdict invariant = replayed.Loops.Single();
        Check.True(!invariant.Proved && invariant.IsBroken, "the Float invariant on an unchecked parameter is Broken by a real run with an infinity");
    }

    [Test]
    private static async Task Text_index_stops_break_only_the_promise_that_evaluates_them(CancellationToken cancellationToken)
    {
        foreach ((string body, bool broken, bool invariant) in (ValueTuple<string, bool, bool>[])
        [
            ("fn f(t: Text) -> Bool\n    ensures t[0] == \"a\" or true\n{\n    return true\n}", true, false),
            ("fn f(t: Text) -> Text\n    ensures result == t[0]\n{\n    return t[0]\n}", false, false),
            ("fn f() -> Bool\n    ensures \"\"[0..1] == \"a\" or true\n{\n    return true\n}", true, false),
            ("fn f(t: Text) {\n    var i = 0\n    while i < 1\n        invariant t[0] == \"a\" or true\n    {\n        i += 1\n    }\n}", true, true),
            ("fn f() {\n    var i = 0\n    while i < 1\n        invariant \"a\"[i] == \"a\" or true\n    {\n        i += 1\n    }\n}", true, true),
        ])
        {
            VerificationReport report = await Counterexamples.VerifyAsync(CoreKit.Lower(body + "\n\nfn main() {}\n", "text-replay.agni"),
                runMain: true, cancellationToken).ConfigureAwait(false);
            Counterexample? example = invariant ? report.Loops.Single(l => l.Promise.IsInvariant).Counterexample
                : report.Promises.Single(p => p.Function == "f").Counterexample;
            Check.Equal(broken, example is not null, body);
            if (example is not null)
            {
                Check.Contains("text index out of range", example.Stop);
                if (body.Contains("t: Text", StringComparison.Ordinal))
                {
                    Check.Equal("t", example.Inputs.Single().Name);
                    Check.Equal("\"\"", example.Inputs.Single().Text);
                }
            }
        }
    }

}
