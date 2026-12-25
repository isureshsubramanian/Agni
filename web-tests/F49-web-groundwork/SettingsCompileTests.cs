using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class SettingsCompileTests
{
    private const string Kinds = """
        type Port = Int where value >= 1 and value <= 65535

        type Name = Text where value.length >= 1

        choice Size {
            Small,
            Large,
        }

        choice Shape {
            Round(size: Int),
            Flat,
        }

        record Inner {
            count: Int
        }

        """;

    [Test]
    private static async Task Settings_mistakes_are_found_when_the_program_is_checked(CancellationToken cancellationToken)
    {
        (string Fields, string Body, string Codes)[] rows =
        [
            ("shop_title: Name\n    port: Port\n    ratio: Float?\n    size: Size?\n    key: Secret?\n    mail: Email\n    day: Moment\n    path_part: FilePath\n    header: HeaderValue\n    page: SitePath\n    site: WebAddress\n    small: Byte\n    flag: Bool", "let s: Shop = read_settings().unwrap()", ""),
            ("count: Int", "let r: Result<Shop, SettingsError> = read_settings()", ""),
            ("count: Int", "let found = read_settings()", "AGNI3920"),
            ("count: Int", "let wrong: Int = read_settings().unwrap()", "AGNI3920"),
            ("count: Int", "let wrong: Inner? = read_settings().unwrap()", "AGNI3920"),
            ("items: List<Text>", "let s: Shop = read_settings().unwrap()", "AGNI3921"),
            ("inner: Inner", "let s: Shop = read_settings().unwrap()", "AGNI3921"),
            ("shape: Shape", "let s: Shop = read_settings().unwrap()", "AGNI3921"),
            ("counts: Map<Text, Int>", "let s: Shop = read_settings().unwrap()", "AGNI3921"),
            ("database_url: Text", "let s: Shop = read_settings().unwrap()", "AGNI3922"),
            ("web_port: Int", "let s: Shop = read_settings().unwrap()", "AGNI3922"),
            ("dotnet_root: Text", "let s: Shop = read_settings().unwrap()", "AGNI3922"),
            ("aspnetcore_urls: Text", "let s: Shop = read_settings().unwrap()", "AGNI3922"),
            ("agni_home: Text", "let s: Shop = read_settings().unwrap()", "AGNI3922"),
            ("home: Text", "let s: Shop = read_settings().unwrap()", "AGNI3922"),
            ("tmp: Text", "let s: Shop = read_settings().unwrap()", "AGNI3922"),
            ("shop_name: Text\n    shop_Name: Text", "let s: Shop = read_settings().unwrap()", "AGNI2016 AGNI3923"),
            ("count: Int", "let made = SettingsError(problems: [])", "AGNI3925"),
            ("count: Int", "let s: Shop = read_settings(1).unwrap()", "AGNI3926"),
        ];
        foreach ((string fields, string body, string codes) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = Kinds + "record Shop {\n    " + fields + "\n}\n\nfn main() {\n    " + body + "\n}\n";
            Check.Equal(codes, await CheckedValuesKit.ErrorCodes(source, cancellationToken).ConfigureAwait(false), fields + " / " + body);
        }

        (string Source, string Codes)[] places =
        [
            ("record Shop {\n    count: Int\n}\n\ntest \"reads\" {\n    let s: Shop = read_settings().unwrap()\n    assert s.count > 0\n}\n", "AGNI3924"),
            ("record Shop {\n    count: Int\n}\n\nfn limit() -> Int {\n    let s: Shop = read_settings().unwrap()\n    return s.count\n}\n\nfn check(n: Int) -> Int\n    requires n < limit()\n{\n    return n\n}\n", "AGNI2800"),
            ("record Shop {\n    count: Int\n}\n\nfn check(n: Int) -> Int\n    requires n < read_settings().unwrap().count\n{\n    return n\n}\n", "AGNI3920 AGNI2800"),
            ("record Shop {\n    count: Int\n}\n\nfn limit() -> Int {\n    let s: Shop = read_settings().unwrap()\n    return s.count\n}\n\ntype Small = Int where value < limit()\n", "AGNI3009 AGNI2800"),
            ("record SettingsError {\n    code: Int\n}\n\nrecord Shop {\n    count: Int\n}\n\nfn main() {\n    let s: Shop = read_settings().unwrap()\n}\n", "AGNI3927"),
            ("record SettingsError {\n    problems: List<Text>\n}\n\nfn read_settings() -> SettingsError {\n    return SettingsError(problems: [\"mine\"])\n}\n\nfn main() {\n    print(\"{read_settings().problems}\")\n}\n", ""),
        ];
        foreach ((string source, string codes) in places)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(codes, await CheckedValuesKit.ErrorCodes(source, cancellationToken).ConfigureAwait(false), source);
        }

        string messages = await CheckedValuesKit.Messages(Kinds + "record Shop {\n    items: List<Text>\n    web_port: Int\n}\n\nfn main() {\n    let s: Shop = read_settings().unwrap()\n}\n", cancellationToken).ConfigureAwait(false);
        Check.Contains("The field 'items' of 'Shop' is a List<Text>, which a setting cannot hold. A setting is Text, Int, Float, Bool, Byte", messages);
        Check.Contains("Secret, Email, Date, Moment, FilePath, HeaderValue, SitePath, WebAddress, a choice whose cases have no fields, or one of these with '?'", messages);
        Check.Contains("The field 'web_port' of 'Shop' would read the setting WEB_PORT, which belongs to the web framework.", messages);
    }
}
