using Agni.TestRunner;
using static Agni.Tests.JsonGroup.JsonKit;

namespace Agni.Tests.JsonGroup;

internal static class JsonReadingTests
{
    private const string AllText = "{\"i\":-5,\"f\":1.5,\"b\":true,\"t\":\"\u00E9\U0001F600\",\"y\":255,\"o\":3,\"l\":[1,2.5],\"s\":[3,1],\"m\":{\"b\":1,\"\":2},\"bigNumber\":\"9223372036854775807\",\"even\":4}";

    private static readonly string[] NotWhole = ["5.0", "5e0", "\"5\"", "0.5", "true", "[]", "{}", "null"];

    private static readonly string[] Largest = ["9007199254740991", "-9007199254740991"];

    private static readonly string[] TooLargeNumbers = ["9007199254740992", "-9007199254740992", "9223372036854775808", new string('9', 500)];

    private static readonly string[] AsText = ["9223372036854775807", "-9223372036854775808", "0"];

    private static readonly string[] Untidy = ["5", "\"05\"", "\"+5\"", "\" 5\"", "\"-0\"", "\"\"", "\"5.0\"", "\"9223372036854775808\"", "\"\u0665\""];

    private static readonly string[] NotBytes = ["256", "-1", "1.0"];

    private static readonly (string Text, int Column)[] BrokenTexts = [("", 1), (" ", 2), ("[1,]", 4), ("[1] [2]", 5), ("[1]x", 4), ("[1", 3), ("[01]", 3), ("\uFEFF[1]", 1), ("[+1]", 2), ("[1]/\u002Ac\u002A/", 4)];

    private static readonly string[] HalfCharacters = ["\"\\ud800\"", "\"a\\udc00\"", "\"\\uD83D\\u0041\""];

    private static readonly string[] ReservedCharacters = ["\uFFFE", "\uFDD0", "\U0010FFFF", "\\uFFFF", "\\uD83F\\uDFFE"];

    private static string Refused(string problem, string kind = "DoesNotFit") => kind + " | " + problem;

    private static string Whole(string message) => Refused("the whole text: " + message);

    [Test(Smoke = true)]
    private static Task Good_texts_are_read_and_written_back(CancellationToken cancellationToken) => CheckAsync(
        "f48good",
        [
            new("the good order (A1)", "order", Good(), "{\"customer\":\"Ann\",\"delivery\":\"express\",\"payment\":{\"kind\":\"card\",\"lastFour\":\"4242\"},\"lines\":[{\"itemId\":7,\"quantity\":2}],\"note\":null,\"labels\":{\"gift\":\"yes\"}}"),
            new("a list at the top (A2)", "lines", " [ {\"quantity\": 2, \"itemId\": 7} ] ", "[{\"itemId\":7,\"quantity\":2}]"),
            new("an empty list (A2)", "lines", "[]", "[]"),
            new("every type (A3)", "all", AllText, AllText),
            new("null and a missing field give None (A5)", "all", AllText.Replace("\"o\":3,", "\"o\":null,", StringComparison.Ordinal).Replace(",\"even\":4", "", StringComparison.Ordinal), AllText.Replace("\"o\":3,", "\"o\":null,", StringComparison.Ordinal).Replace("\"even\":4", "\"even\":null", StringComparison.Ordinal)),
            new("200 emoji are 200 characters (A5)", "order", Good(more: ",\"note\":\"" + string.Concat(Enumerable.Repeat("\U0001F600", 200)) + "\""), Good(more: "").Replace(",\"labels\"", ",\"note\":\"" + string.Concat(Enumerable.Repeat("\U0001F600", 200)) + "\",\"labels\"", StringComparison.Ordinal)),
            new("kind may stand last (A7)", "payment", "{\"lastFour\":\"1\",\"kind\":\"card\"}", "{\"kind\":\"card\",\"lastFour\":\"1\"}"),
            new("a case without fields (A7)", "payment", "{\"kind\":\"cash\"}", "{\"kind\":\"cash\"}"),
            new("kind last at every level (F2)", "tree", "{\"items\":[{\"items\":[{\"n\":1,\"kind\":\"leaf\"},{\"items\":[],\"kind\":\"node\"}],\"kind\":\"node\"}],\"kind\":\"node\"}", "{\"kind\":\"node\",\"items\":[{\"kind\":\"node\",\"items\":[{\"kind\":\"leaf\",\"n\":1},{\"kind\":\"node\",\"items\":[]}]}]}"),
            new("unknown fields may be skipped (A9)", "rate", "{\"x\":{\"a\":[1,{\"b\":2}]},\"currency\":\"EUR\",\"y\":[],\"rate\":1}", "{\"currency\":\"EUR\",\"rate\":1}", 1),
            new("unknown fields are skipped at every level (A9)", "order", Good(payment: "{\"x\":1,\"kind\":\"cash\"}", lines: "[{\"itemId\":7,\"x\":[],\"quantity\":2}]"), "{\"customer\":\"Ann\",\"delivery\":\"express\",\"payment\":{\"kind\":\"cash\"},\"lines\":[{\"itemId\":7,\"quantity\":2}],\"note\":null,\"labels\":{\"gift\":\"yes\"}}", 1),
            new("a generic record", "page", "{\"items\":[\"standard\",\"express\"],\"next\":\"9007199254740993\"}", "{\"items\":[\"standard\",\"express\"],\"next\":\"9007199254740993\"}"),
            new("rules inside a map", "rules", "{\"a\":99,\"b\":null}", "{\"a\":99,\"b\":null}"),
            new("a bare text is JSON (J-16)", "text", "\"\\uD83D\\uDE00\\\\ud800\\/\"", "\"\U0001F600\\\\ud800/\""),
        ],
        cancellationToken);

    [Test]
    private static Task Texts_that_do_not_fit_name_the_place_and_the_reason(CancellationToken cancellationToken) => CheckAsync(
        "f48refused",
        [
            new("three mistakes together (C1)", "order", Good(delivery: "\"drone\"", payment: "{\"kind\":\"cash\"}", lines: "[{\"itemId\":7,\"quantity\":5000}]", more: ",\"admin\":true"), "DoesNotFit | delivery: must be one of standard, express | lines[0].quantity: must be from 1 to 1000 | admin: this field is not known"),
            new("the Agni name is not the JSON name (A4)", "lines", "[{\"item_id\":7,\"quantity\":2}]", "DoesNotFit | [0].item_id: this field is not known | [0].itemId: is missing"),
            new("null for a needed field (A6)", "order", Good(customer: "null"), Refused("customer: must be a text")),
            new("missing fields (A6)", "rate", "{}", "DoesNotFit | currency: is missing | rate: is missing"),
            new("a rule of a text (A5)", "order", Good(more: ",\"note\":\"" + new string('x', 201) + "\""), Refused("note: must have at most 200 characters")),
            new("the first rule that breaks", "rules", "{\"a\":0,\"b\":100,\"c\":1001}", "DoesNotFit | [\"a\"]: must be from 1 to 1000 | [\"b\"]: must be less than 100 | [\"c\"]: must be from 1 to 1000"),
            new("a rule without a plain sentence", "all", AllText.Replace("\"even\":4", "\"even\":5", StringComparison.Ordinal), Refused("even: must follow the rule 'value % 2 == 0'")),
            new("an extra field of a case (A7)", "payment", "{\"kind\":\"cash\",\"lastFour\":\"1\"}", Refused("lastFour: this field is not known")),
            new("no kind (A7)", "payment", "{\"lastFour\":\"1\"}", Refused("kind: is missing")),
            new("kind twice (A7)", "payment", "{\"kind\":\"cash\",\"kind\":\"cash\"}", Refused("kind: is there twice"), 1),
            new("another kind, and reading goes on (A7)", "payments", "[{\"kind\":\"gold\"},{\"kind\":1,\"a\":[1]},\"cash\"]", "DoesNotFit | [0].kind: must be one of cash, card | [1].kind: must be one of cash, card | [2]: must be an object with a kind"),
            new("skipping still checks the used fields (A9)", "rate", "{\"currency\":5,\"rate\":1,\"source\":1}", Refused("currency: must be a text"), 1),
            new("a field twice, once in codes (A10)", "rate", "{\"currency\":\"E\",\"\\u0063urrency\":\"F\",\"rate\":1}", Refused("currency: is there twice"), 1),
            new("an unknown field twice and twice inside a skipped one", "rate", "{\"a\":{\"b\":[1,{\"c\":1,\"\\u0063\":2}]},\"currency\":\"E\",\"a\":1,\"rate\":1}", "DoesNotFit | a.b[1].c: is there twice | a: is there twice", 1),
            new("other capitals (A11)", "rate", "{\"Currency\":\"E\",\"rate\":1}", "DoesNotFit | Currency: this field is not known | currency: is missing"),
            new("a key twice (A12)", "map", "{\"a\":\"x\",\"\\u0061\":2}", "DoesNotFit | [\"a\"]: must be a whole number | [\"a\"]: is there twice"),
            new("an item twice in a set (A12)", "set", "[1,2,1]", Refused("[2]: is in the list twice")),
            new("a strange unknown name is not repeated (C4)", "rate", "{\"currency\":\"E\",\"<script>\":1,\"rate\":1}", Refused("[field 2]: this field is not known")),
            new("a strange key is not repeated (C4)", "map", "{\"<b>\":\"x\"}", Refused("[entry 1]: must be a whole number")),
            new("the refused value is not repeated (C3)", "order", Good(delivery: "\"hunter2\""), Refused("delivery: must be one of standard, express")),
            new("a wrong kind leaves no trace in the next place", "order", Good(payment: "{\"kind\":\"gold\"}", lines: "[{\"itemId\":7,\"quantity\":0}]"), "DoesNotFit | payment.kind: must be one of cash, card | lines[0].quantity: must be from 1 to 1000"),
            new("20 of many mistakes (C2)", "ints", "[" + string.Join(",", Enumerable.Repeat("\"x\"", 500)) + "]", "DoesNotFit" + string.Concat(Enumerable.Range(0, 20).Select(static i => " | [" + i + "]: must be a whole number"))),
            new("a wrong kind of value everywhere (C6)", "all", "{\"i\":[],\"f\":{},\"b\":1,\"t\":2,\"y\":\"1\",\"o\":\"1\",\"l\":{},\"s\":1,\"m\":[],\"bigNumber\":7,\"even\":true}", "DoesNotFit | i: must be a whole number | f: must be a number | b: must be true or false | t: must be a text | y: must be a whole number from 0 to 255 | o: must be a whole number | l: must be a list | s: must be a list | m: must be an object | bigNumber: must be a whole number written as text | even: must be a whole number"),
        ],
        cancellationToken);

    [Test]
    private static Task Numbers_are_exact(CancellationToken cancellationToken)
    {
        const string Beyond = "must be from -9007199254740991 to 9007199254740991";
        string Big(string written) => "{\"items\":[],\"next\":" + written + "}";
        const string NotText = "next: must be a whole number written as text";
        return CheckAsync(
            "f48numbers",
            [
                .. NotWhole.Select(static n => new Row("not a whole number (B1) " + n, "int", n, Whole("must be a whole number"))),
                new("minus zero (B1)", "int", "-0", "0"),
                .. Largest.Select(static n => new Row("the largest number (B2) " + n, "int", n, n)),
                .. TooLargeNumbers.Select(n => new Row("too large (B2) " + n, "int", n, Whole(Beyond), 1)),
                .. AsText.Select(n => new Row("as text (B3) " + n, "page", Big("\"" + n + "\""), Big("\"" + n + "\""))),
                .. Untidy.Select(n => new Row("untidy text (B3) " + n, "page", Big(n), Refused(NotText))),
                new("a decimal from a whole number (B4)", "float", "5", "5"),
                new("a very small decimal (B4)", "float", "1e-999", "0"),
                new("the largest decimal (B4)", "float", "1.7976931348623157e308", "1.7976931348623157E+308"),
                new("a decimal too large (B4)", "float", "-1e999", Whole("is too large for a Float")),
                new("a text is no decimal (B4)", "float", "\"NaN\"", Whole("must be a number")),
                new("bytes (B5)", "byte", "255", "255"),
                .. NotBytes.Select(static n => new Row("not a byte (B5) " + n, "byte", n, Whole("must be a whole number from 0 to 255"))),
            ],
            cancellationToken);
    }

    [Test]
    private static Task Limits_and_broken_texts(CancellationToken cancellationToken)
    {
        static string Deep(int levels) => new string('[', levels) + new string(']', levels);
        static string Extra(string value) => "{\"currency\":\"E\",\"rate\":1,\"x\":" + value + "}";
        static string Wide(int fields) => "{\"currency\":\"E\",\"rate\":1," + string.Join(",", Enumerable.Range(0, fields - 2).Select(static i => "\"x" + i + "\":1")) + "}";
        static string Numbers(int count) => "[" + string.Join(",", Enumerable.Range(1, count)) + "]";
        const string Rate = "{\"currency\":\"E\",\"rate\":1}";
        static string Broken(string place, string message = "this is not JSON") => Refused(place + ": " + message, "NotJson");
        return CheckAsync(
            "f48limits",
            [
                new("32 levels in a skipped field (D1)", "rate", Extra(Deep(31)), Rate, 1),
                new("33 levels in a skipped field (D1)", "rate", Extra(Deep(32)), Refused("x: is nested deeper than 32 levels", "TooLarge"), 1),
                new("33 levels where a text belongs (D1)", "rate", "{\"currency\":" + Deep(32) + "}", Refused("currency: is nested deeper than 32 levels", "TooLarge")),
                new("200 fields (D2)", "rate", Wide(200), Rate, 1),
                new("201 fields (D2)", "rate", Wide(201), Refused("the whole text: has more than 200 fields", "TooLarge"), 1),
                new("300 fields in a skipped object, and one twice", "rate", "{\"currency\":\"E\",\"rate\":1,\"x\":" + Wide(300) + ",\"y\":[0,{\"a\":1,\"a\":2}]}", "DoesNotFit | y[1].a: is there twice", 1),
                new("33 levels in the second item", "ints", "[1," + Deep(32) + "]", Refused("[1]: is nested deeper than 32 levels", "TooLarge")),
                new("1,000 items (D3)", "ints", Numbers(1000), Numbers(1000)),
                new("1,001 items (D3)", "ints", Numbers(1001), Refused("the whole text: has more than 1000 items", "TooLarge")),
                new("most: for a list (D3)", "ints", "[1,2,3,4]", Refused("the whole text: has more than 3 items", "TooLarge"), 2),
                new("most: is included (D3)", "ints", "[1,2,3]", "[1,2,3]", 2),
                new("most: for a set (D3)", "set", "[1,2,3,4]", Refused("the whole text: has more than 3 items", "TooLarge"), 2),
                new("most: for a map (D3)", "map", "{\"a\":1,\"b\":2,\"c\":3,\"d\":4}", Refused("the whole text: has more than 3 entries", "TooLarge"), 2),
                .. BrokenTexts
                    .Select(static t => new Row("broken (D4) " + t.Text, "ints", t.Text, Broken("line 1, column " + t.Column))),
                new("an optional record from no text", "maybe", "", Broken("line 1, column 1")),
                new("an optional record from half a character", "maybe", "\"\\ud800\"", Broken("line 1, column 2", "half a character is not allowed")),
                new("a value after the 20th problem", "keyed", "{" + string.Join(",", Enumerable.Range(0, 20).Select(static i => "\"key" + i + "\":{\"currency\":\"E\",\"rate\":1}")) + "}", "DoesNotFit" + string.Concat(Enumerable.Range(0, 20).Select(static i => " | [\"key" + i + "\"]: has a name that must have at most 3 characters"))),
                new("broken after the 20th problem", "ints", "[" + string.Concat(Enumerable.Repeat("\"x\",", 20)) + "]", Broken("line 1, column 82")),
                new("broken on the second line (C5)", "rate", "{\"currency\": 5,\n \"\u00E9\": tru }", Broken("line 2, column 10")),
                .. HalfCharacters.Select(static t => new Row("half a character (F4) " + t, "text", t, Broken("line 1, column " + (t[1] == 'a' ? 3 : 2), "half a character is not allowed"))),
                new("half a character in a skipped name (F4)", "rate", "{\"\\ud800\":1}", Broken("line 1, column 3", "half a character is not allowed"), 1),
                .. ReservedCharacters.Select(static t => new Row("a reserved character (F5) " + t, "text", "\"a" + t + "\"", Broken("line 1, column 3", "a reserved character is not allowed"))),
            ],
            cancellationToken);
    }
}
