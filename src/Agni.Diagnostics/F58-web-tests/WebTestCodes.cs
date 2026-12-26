namespace Agni.Diagnostics;

public static class WebTestCodes
{
    public static readonly DiagnosticCodeInfo WebTestNeedsWeb = new(
        "AGNI4050", "Web test in a program without [web]",
        "'test_server' starts the web program of the test in memory, and only a program whose agni.toml has a [web] part is one. Add [web] to agni.toml, or call the functions directly in the test.");

    public static readonly DiagnosticCodeInfo WebTestOutsideTests = new(
        "AGNI4051", "Web test part outside a test",
        "'test_server', its visitors and their requests exist only in 'test' blocks and in functions that only tests reach; the finished program never holds them.");

    public static readonly DiagnosticCodeInfo WebTestSettingsWrong = new(
        "AGNI4052", "Test server given the wrong settings",
        "'test_server' takes the same settings record as 'serve' in main, and nothing when 'serve' gets none. The database comes from DATABASE_TEST_URL and is never given.");

    public static readonly DiagnosticCodeInfo VisitorWrong = new(
        "AGNI4053", "Visitor of a web test written wrongly",
        "A signed-in visitor is written shop.visitor(\"ann@example.com\", roles: [Staff], fresh: true); 'roles:' and 'fresh:' may be left out. Someone who is not signed in is shop.stranger().");

    public static readonly DiagnosticCodeInfo VisitorDevice = new(
        "AGNI4054", "Security device in a web test",
        "Security devices (passkeys) are not available yet, so no visitor can have one. Remove 'device:'.");

    public static readonly DiagnosticCodeInfo VisitorRolesWrong = new(
        "AGNI4055", "Roles of a visitor written wrongly",
        "'roles:' takes a list of roles written directly, such as [Staff, Manager]: cases without fields of the choice the route lines use for roles.");

    public static readonly DiagnosticCodeInfo VisitorNeedsAccounts = new(
        "AGNI4056", "Signed-in visitor in a program without accounts",
        "Nobody can sign in to a program without an 'accounts' line, so a test cannot name a signed-in person either. Use shop.stranger(), or add the accounts line.");

    public static readonly DiagnosticCodeInfo WebTestAddressWrong = new(
        "AGNI4057", "Request of a web test without a link",
        "A request names its route with 'link', written directly in the call: ann.send(link get_order(id: 1)). Only the built-in addresses below \"/account/\" are written as text.");

    public static readonly DiagnosticCodeInfo WebTestBodyWrong = new(
        "AGNI4058", "Body of a test request does not fit the route",
        "'send' takes 'body:' with the type the route asks for, and none for a route without a body. 'send_text' sends the text as it is. A test does not send files.");

    public static readonly DiagnosticCodeInfo PretendWrong = new(
        "AGNI4059", "Pretended site written wrongly",
        "'pretend' takes a site from the calls list in agni.toml, written as text, and the JSON text it answers: shop.pretend(\"https://rates.example.com\", \"\\{\\\"rate\\\": 2.0}\").");

    public static readonly DiagnosticCodeInfo WebTestNotAwaited = new(
        "AGNI4060", "Request of a web test is not waited for on its own",
        "'test_server', 'send' and 'send_text' are waited for as steps of their own: 'let answer = await ann.send(...)'.");

    public static readonly DiagnosticCodeInfo WebTestAnswerWrong = new(
        "AGNI4061", "Answer of a web test read wrongly",
        "An answer has the fields status and text and the functions read(), problem() and header(\"Name\"). 'read()' reads the JSON into the type written where it is kept: let order: Order = answer.read().unwrap().");

    public static readonly DiagnosticCodeInfo WebTestValueMade = new(
        "AGNI4062", "Value of a web test made by the program",
        "A TestServer comes from 'await test_server(...)', a Visitor from the server, and a TestAnswer from a request. The program cannot make them.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } =
    [
        WebTestNeedsWeb, WebTestOutsideTests, WebTestSettingsWrong, VisitorWrong, VisitorDevice, VisitorRolesWrong, VisitorNeedsAccounts,
        WebTestAddressWrong, WebTestBodyWrong, PretendWrong, WebTestNotAwaited, WebTestAnswerWrong, WebTestValueMade,
    ];
}
