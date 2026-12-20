using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Semantics;
using Agni.TestRunner;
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
            ("Float method with an argument", "let x: Float = 1.0\n    let n = x.is_nan(1)", DiagnosticCodes.WrongArgumentCount, "'.is_nan()' takes no arguments, but this call gives 1."),
            ("Float method on an Int", "let x: Int = 1\n    let n = x.is_finite()", DiagnosticCodes.TypeMismatch, "'.is_finite()' works on Float; this value is Int."),
            ("length with brackets", "let n = t.length()", DiagnosticCodes.NotAFunction, "'length' is the number of characters, read without brackets: 't.length'."),
            ("a misspelt name", "let n = t.lenght", DiagnosticCodes.UnknownField, "A Text has nothing named 'lenght'. It has 'length', 'contains(part)', 'starts_with(prefix)' and 'ends_with(suffix)', and a part is read with 't[a..b]' or 't[i]'."),
            ("a function read without brackets", "let n = t.contains", DiagnosticCodes.UnknownField, "'contains' is a function of a Text; call it with brackets: '.contains(...)'."),
            ("a number where a text is needed", "let n = t.contains(5)", DiagnosticCodes.TypeMismatch, "Parameter 'part' of 'contains' is Text, but this is Int."),
            ("a text as a position", "let n = t[\"a\"]", DiagnosticCodes.TypeMismatch, "A position in a text is an Int, but this is Text."),
            ("a Bool as the start of a part", "let n = t[true..2]", DiagnosticCodes.TypeMismatch, "The ends of a range are Int, but this is Bool."),
            ("the wrong label", "let n = t.starts_with(suffix: \"a\")", DiagnosticCodes.ArgumentNameMismatch, "This argument is labelled 'suffix', but the parameter of 'starts_with' in this position is 'prefix'."),
            ("two arguments", "let n = t.ends_with(\"a\", \"b\")", DiagnosticCodes.WrongArgumentCount, "'ends_with' takes 1 argument (suffix: Text), but this call gives 2."),
            ("a function Agni does not have yet", "let n = t.to_upper()", DiagnosticCodes.NotYetSupported, "Calling '.to_upper()' on a value is not yet supported"),
        ])
        {
            Diagnostic found = BodyRejectedWith("    let t = \"abc\"\n    " + body + "\n    print(\"{n}\")", code);
            Check.True(found.Message.StartsWith(message, StringComparison.Ordinal), $"{label}: the message starts with \"{message}\", but it is \"{found.Message}\"");
        }

        Diagnostic rule = RejectedWith("type Code = Text where value[0] == \"A\"\n\nfn main() {\n    let c: Code = \"Ab\"\n    print(c)\n}\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("could go past the end of a text when reading a character or a part, and stop the program; use starts_with, ends_with or contains, which never stop.", rule.Message);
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
                "Float classification promises stay open even when the expression simplifies",
                FloatPromises,
                [
                    new("finite", "requires x.is_finite()", Limits.FloatClassification),
                    new("finite", "ensures not result.is_nan()", Limits.FloatClassification),
                    new("tautology", "ensures true or x.is_nan()", Limits.FloatClassification),
                    new("wrong", "ensures result.is_nan()", Limits.FloatClassification),
                ]),
            new(
                "a part out of range in a promise is not Proved even when the rest is always true",
                "fn f(t: Text) -> Bool\n    ensures (t[0..5] == \"a\") or true\n{\n    return true\n}\n\n"
                + "fn g(t: Text) -> Int\n    ensures t[0] == t[0] or true\n{\n    return 1\n}\n\n"
                + "fn main() {\n    print(\"{f(\"abcdef\")} {g(\"a\")}\")\n}\n",
                [new("f", "ensures (t[0..5] == \"a\") or true", string.Empty), new("g", "ensures t[0] == t[0] or true", string.Empty)]),
            new(
                "facts about text functions wait for the text proofs",
                "fn join(a: Text, b: Text) -> Text\n    ensures result.length == a.length + b.length\n{\n    return \"{a}{b}\"\n}\n\n"
                + "fn first(t: Text) -> Text\n    requires t.length > 0\n    ensures result.length == 1 and t.starts_with(result)\n{\n    return t[0]\n}\n\n"
                + "fn bad(t: Text) -> Int\n    ensures result == 2\n{\n    return \"\\u{1F600}\".length\n}\n\n"
                + "fn main() {\n    print(\"{join(\"a\", \"b\")} {first(\"x\")}\")\n}\n",
                [
                    new("join", "ensures result.length == a.length + b.length", string.Empty),
                    new("first", "ensures result.length == 1 and t.starts_with(result)", string.Empty),
                    new("bad", "ensures result == 2", string.Empty),
                ]),
            new(
                "a promise that holds whatever the text functions give is Proved",
                "fn k(t: Text) -> Bool\n    ensures result or not result\n{\n    return t.contains(\"a\")\n}\n\nfn main() {\n    print(\"{k(\"a\")}\")\n}\n",
                [new("k", "ensures result or not result")]),
        ],
        cancellationToken);

        VerificationReport replayed = await Counterexamples.VerifyAsync(CoreKit.Lower(FloatPromises, "f25floatproofs.agni"), runMain: true, cancellationToken).ConfigureAwait(false);
        Check.True(replayed.Promises.All(p => !p.Proved && !p.IsBroken && p.Reason == Limits.FloatClassification), "Float classification promises stay open after replay");
        LoopVerdict invariant = replayed.Loops.Single();
        Check.True(!invariant.Proved && !invariant.IsBroken && invariant.Reason == Limits.FloatClassification, "the Float invariant stays open after replay");
    }
}
