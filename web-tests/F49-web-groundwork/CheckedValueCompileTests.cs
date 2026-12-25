using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class CheckedValueCompileTests
{
    private const string Login = """
        record Login {
            name: Text
            password: Secret
        }

        record Outer {
            login: Login
        }

        record Box<T> {
            item: T
        }

        fn show<T>(x: T) -> Text {
            return "{x}"
        }

        interface Named {
            fn label() -> Text
        }

        record Badge: Named {
            password: Secret

            fn label() -> Text {
                return "badge"
            }
        }

        fn take(given: Named) {
            print("{given}")
        }

        """;

    [Test]
    private static async Task Written_texts_are_checked_where_a_checked_type_is_wanted(CancellationToken cancellationToken)
    {
        (string Body, string Codes)[] rows =
        [
            ("let d: Date = \"2026-12-25\"", ""),
            ("let d: Date = \"2027-02-29\"", "AGNI3826"),
            ("let m: Moment = \"2026-12-25T10:30:00Z\"", ""),
            ("let m: Moment = \"2026-12-25 10:30\"", "AGNI3826"),
            ("let e: Email = \"ann@example.com\"", ""),
            ("let p: FilePath = \"../x\"", "AGNI3826"),
            ("let h: HeaderValue = \"a\\nb\"", "AGNI3826"),
            ("let s: SitePath = \"//evil.example.com\"", "AGNI3826"),
            ("let w: WebAddress = \"https://example.com\"", ""),
            ("let d: Date = t", "AGNI3827"),
            ("let d: Date = \"{t}\"", "AGNI3827"),
            ("let e: Email = \"a@b.co\"\n    let same = e == \"a@b.co\"", ""),
            ("let e: Email = \"a@b.co\"\n    let same = e == t", "AGNI3827"),
            ("let e: Email = \"a@b.co\"\n    let same = e == \"nobody\"", "AGNI3826"),
            ("let d: Date = \"2026-12-25\"\n    let later = d < \"2027-01-01\"", ""),
            ("let e: Email = \"a@b.co\"\n    let later = e < e", "AGNI2007"),
            ("let e: Email = \"a@b.co\"\n    let plain: Text = e\n    print(\"{e} {plain}\")", ""),
            ("let d: Result<Date, Text> = Date.from(t)", ""),
            ("let d = Date.parse(t)", "AGNI3003"),
            ("let m: Moment = now()", ""),
            ("print(\"\")\n}\n\nfn late(m: Moment) -> Bool\n    ensures result == (m < now())\n{\n    return m < now()", "AGNI2800"),
            ("print(\"\")\n}\n\nfn clock() -> Moment {\n    return now()\n}\n\nfn again() -> Moment\n    ensures result == clock()\n{\n    return clock()", "AGNI2800"),
        ];
        foreach ((string body, string codes) in rows)
        {
            string source = "fn main() {\n}\n\nfn work(t: Text) {\n    " + body + "\n}\n";
            Check.Equal(codes, await CheckedValuesKit.ErrorCodes(source, cancellationToken).ConfigureAwait(false), body);
        }

        string message = await CheckedValuesKit.Messages("fn work(t: Text) -> Date {\n    return t\n}\n", cancellationToken).ConfigureAwait(false);
        Check.Contains("Date.from(text)", message);
    }

    [Test]
    private static async Task Secret_misuse_is_refused_naming_the_fix(CancellationToken cancellationToken)
    {
        (string Body, string Codes, string Fix)[] rows =
        [
            ("print(s)", "AGNI3820", "same_secret"),
            ("let t = \"{s}\"", "AGNI3820", "Keep it a Secret"),
            ("let t = \"{l}\"", "AGNI3820", "holds a Secret"),
            ("let t = \"{o}\"", "AGNI3820", "holds a Secret"),
            ("let t: Text = s", "AGNI3820", "never turned into Text"),
            ("let j = to_json(o)", "AGNI3820", "written as JSON"),
            ("Write(s)", "AGNI3820", "Keep it a Secret"),
            ("let same = s == s", "AGNI3821", "same_secret(a, b)"),
            ("let same = l != l", "AGNI3821", "same_secret(a, b)"),
            ("let keys: Map<Secret, Int> = [:]", "AGNI3822", "such as an id"),
            ("let items = Set([s])", "AGNI3822", "such as an id"),
            ("let n = r.unwrap()", "AGNI3823", "match"),
            ("let t = show(s)", "AGNI3825", "its own type"),
            ("let found = [s].contains(s)", "AGNI3821", "same_secret(a, b)"),
            ("let alike = same_items([s], [s])", "AGNI3825", "its own type"),
            ("let b = Box(item: s)", "AGNI3825", "its own type"),
            ("let n: Named = Badge(password: s)", "AGNI3825", "Named"),
            ("let n: List<Named> = [Badge(password: s)]", "AGNI3825", "Named"),
            ("take(Badge(password: s))", "AGNI3825", "Named"),
            ("let made = Secret.from(\"x\")", "AGNI3820", "test_secret"),
            ("let earlier = s < s", "AGNI2007", ""),
            ("let ok = same_secret(s, l.password)", "", ""),
            ("let kept = Login(name: \"ann\", password: s)", "", ""),
        ];
        foreach ((string body, string codes, string fix) in rows)
        {
            string source = "foreign \"System.Console\" {\n    fn Write(text: Text)\n}\n\n" + Login
                + "fn main() {\n}\n\nfn work(s: Secret, l: Login, o: Outer, r: Result<Int, Secret>) {\n    " + body + "\n}\n";
            string messages = await CheckedValuesKit.Messages(source, cancellationToken).ConfigureAwait(false);
            Check.Equal(codes, await CheckedValuesKit.ErrorCodes(source, cancellationToken).ConfigureAwait(false), body + "\n" + messages);
            Check.Contains(fix, messages);
        }

        string dotnet = await CheckedValuesKit.ErrorCodes("foreign \"System.Console\" {\n    fn Write(text: Secret)\n}\n", cancellationToken).ConfigureAwait(false);
        Check.Contains("AGNI3820", dotnet);
    }

    [Test]
    private static async Task Test_secret_is_allowed_only_where_main_and_public_functions_cannot_reach(CancellationToken cancellationToken)
    {
        (string Source, string Codes)[] rows =
        [
            ("fn main() {\n}\n\ntest \"secrets\" {\n    assert same_secret(test_secret(\"a\"), test_secret(\"a\"))\n}\n", ""),
            ("fn main() {\n}\n\nfn helper() -> Secret {\n    return test_secret(\"a\")\n}\n\ntest \"secrets\" {\n    assert same_secret(helper(), helper())\n}\n", ""),
            ("fn main() {\n    let s = helper()\n}\n\nfn helper() -> Secret {\n    return test_secret(\"a\")\n}\n", "AGNI3824"),
            ("fn main() {\n    let s = middle()\n}\n\nfn middle() -> Secret {\n    return helper()\n}\n\nfn helper() -> Secret {\n    return test_secret(\"a\")\n}\n", "AGNI3824"),
            ("INTENT Gives a secret.\npub fn helper() -> Secret {\n    return test_secret(\"a\")\n}\n", "AGNI3824"),
            ("fn main() {\n    let s = test_secret(\"a\")\n}\n", "AGNI3824"),
        ];
        foreach ((string written, string codes) in rows)
        {
            string source = written.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);
            Check.Equal(codes, await CheckedValuesKit.ErrorCodes(source, cancellationToken).ConfigureAwait(false), source);
        }
    }
}
