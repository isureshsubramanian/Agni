namespace Agni.Diagnostics;

public static class WebCallCodes
{
    public static readonly DiagnosticCodeInfo WebAddressWrong = new(
        "AGNI3960", "Address of another site written wrong",
        "Write web\"https://site.example/piece?name={value}\": https only, a site name in small letters without a user name, an IP address or a trailing dot, path pieces and query names of letters, digits and - . _ ~, no '..' piece and no '#'.");

    public static readonly DiagnosticCodeInfo WebAddressValuePlace = new(
        "AGNI3961", "Value inserted outside a path piece or query value",
        "The site and the query names are written out; a {value} stands only in a piece of the path or in a query value, where it is encoded.");

    public static readonly DiagnosticCodeInfo WebAddressValueType = new(
        "AGNI3962", "Value cannot stand in an address",
        "Insert an Int, Float, Bool, Byte, Text, a checked value, a type with a rule over one of them, or a choice without fields. A Secret goes into 'bearer:', never into the address.");

    public static readonly DiagnosticCodeInfo WebSiteNotListed = new(
        "AGNI3963", "Site is not listed in agni.toml",
        "Every site the program calls is listed under [web] in agni.toml, as in calls = \"https://rates.example.com\".");

    public static readonly DiagnosticCodeInfo WebCallsNeedWeb = new(
        "AGNI3964", "Call to another site without [web]",
        "Add a [web] part to agni.toml with the sites that are called, as in calls = \"https://rates.example.com\". A library calls no other site: make the call in the program that uses the library.");

    public static readonly DiagnosticCodeInfo WebCallAddressNotWritten = new(
        "AGNI3965", "Address of a call not written in the call",
        "Write the address as web\"https://...\" right in the call, so that a visitor can never choose where the server calls.");

    public static readonly DiagnosticCodeInfo WebCallArgumentsWrong = new(
        "AGNI3966", "Call to another site given the wrong things",
        "web_get and web_delete take the address and 'bearer:'; web_post and web_put take the address, the body and 'bearer:'. 'bearer:' takes a Secret.");

    public static readonly DiagnosticCodeInfo WebCallTypeWrong = new(
        "AGNI3967", "Answer or body of a call is not JSON",
        "Keep the answer in a type JSON can hold, as in 'let rate: Result<Rate, CallError> = await web_get(...)', or in Nothing; a body is a value to_json can write, and may hold a Secret.");

    public static readonly DiagnosticCodeInfo WebCallInTransaction = new(
        "AGNI3968", "Call to another site inside a transaction",
        "A transaction would wait for the other site. Call the site before or after the 'transaction' block.");

    public static readonly DiagnosticCodeInfo WebCallInGetRoute = new(
        "AGNI3969", "Get route changes another site",
        "A get route only reads. Use web_get there, or answer a post, put or delete route instead.");

    public static readonly DiagnosticCodeInfo WebCallNotAwaited = new(
        "AGNI3970", "Call to another site is not waited for on its own",
        "Write 'await web_get(...)' as its own step, not as an item of a parallel block.");

    public static readonly DiagnosticCodeInfo WebAddressMisplaced = new(
        "AGNI3971", "web\"...\" where no value is written",
        "web\"...\" is an address value. Use ordinary text for route lines, patterns, test names and the like.");

    public static readonly DiagnosticCodeInfo CallErrorHidden = new(
        "AGNI3972", "Own CallError hides the built-in one",
        "Calls to other sites give the built-in CallError, and this program has its own type of that name. Rename your type.");
}
