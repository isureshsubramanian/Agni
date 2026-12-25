namespace Agni.Diagnostics;

public static class WebSiteCodes
{
    public static readonly DiagnosticCodeInfo ServeNeedsWeb = new(
        "AGNI3930", "'serve' outside a web program",
        "'serve' starts the web server of a program whose agni.toml has a [web] part. Add [web], or name a function of your own 'serve'.");

    public static readonly DiagnosticCodeInfo ServeOutsideMain = new(
        "AGNI3931", "'serve' outside main",
        "'serve' runs until the program is asked to stop, so only main calls it; a test never starts the server.");

    public static readonly DiagnosticCodeInfo ServeTwice = new(
        "AGNI3932", "'serve' called twice",
        "A program starts its web server once; one call of 'serve' serves every route.");

    public static readonly DiagnosticCodeInfo ServeArgumentsWrong = new(
        "AGNI3933", "'serve' given the wrong values",
        "'serve' is called as serve(), serve(db), serve(settings) or serve(db, settings): the Database, then a record of settings declared in the program.");

    public static readonly DiagnosticCodeInfo RoutePartNotServed = new(
        "AGNI3934", "Route asks for a part that 'serve' does not give",
        "A route function gets the Database and the settings record from the values of 'serve'. Give the part to 'serve', or take the parameter away.");

    public static readonly DiagnosticCodeInfo RouteAnswerWrong = new(
        "AGNI3935", "Route answer type has no meaning on the web",
        "A route function gives back a value written as JSON, Created<T>, Nothing or Result<T, Problem>. It cannot give back a function value, a keeper, 'T?', or a record that holds a Secret.");

    public static readonly DiagnosticCodeInfo RouteFailureWithoutStatus = new(
        "AGNI3936", "Route failure without a status",
        "The failure of a route's Result is a choice whose every case has 'status' and a fixed text, so each failure becomes a clear answer.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } =
    [
        ServeNeedsWeb, ServeOutsideMain, ServeTwice, ServeArgumentsWrong, RoutePartNotServed, RouteAnswerWrong, RouteFailureWithoutStatus,
    ];
}
