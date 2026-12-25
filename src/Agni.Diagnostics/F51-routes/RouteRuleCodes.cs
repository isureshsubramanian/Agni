namespace Agni.Diagnostics;

public static class RouteRuleCodes
{
    public static readonly DiagnosticCodeInfo PrintReachedByRoute = new(
        "AGNI3897", "'print' in code that a route reaches",
        "A web server has no screen: what 'print' writes from a request is lost or mixed with other requests. Write one line of the program's log with "
        + "log(\"Order saved\", order: id) instead. main before serve, tests and programs without routes keep print.");

    public static readonly DiagnosticCodeInfo LogOutsideWebProgram = new(
        "AGNI3898", "'log' outside a web program",
        "log writes a line to the log of a web server, so only a program whose agni.toml has a [web] part has it. Use print in other programs, "
        + "or name a function of your own 'log'.");

    public static readonly DiagnosticCodeInfo LogValueWrong = new(
        "AGNI3899", "Value that the log cannot hold",
        "A value of log is Int, Float, Bool, Byte, Text, Date, Moment, a range type or a choice without fields. A Secret, an Email, a record, "
        + "a list or an optional value is never written to the log; give the number or the part that is needed.");

    public static readonly DiagnosticCodeInfo LogLineWrong = new(
        "AGNI3937", "Log line not written right",
        "A log line is written log(\"Order saved\", order: id): first a fixed text without inserted values, then the values, each with its own name.");

    public static readonly DiagnosticCodeInfo PersonalLogged = new(
        "AGNI3938", "Personal field given to the log",
        "A field marked 'personal' is never written to the log. Leave it out, or log a number that stands for the person.");

    public static readonly DiagnosticCodeInfo PersonalMarkWrong = new(
        "AGNI3939", "'personal' not understood",
        "'personal' stands once after the type of a field, as in 'email: Email personal'.");

    public static readonly DiagnosticCodeInfo FrameworkTableUsed = new(
        "AGNI3980", "Command uses a table of the framework",
        "Tables whose name starts with agni_ belong to the framework, which keeps logins, sessions and the record of changes there. A command of a "
        + "program with routes never reads or changes them; give your own tables other names.");

    public static readonly DiagnosticCodeInfo SharedLineNotApproved = new(
        "AGNI3981", "Shared line not approved",
        "A shared line lets every caller of the routes reach every row of the table. A person approves every new shared line once, in the same step as "
        + "public routes: 'agni contracts name.agni --approve' at a terminal. agni build, run and verify refuse it until then.");

    public static IReadOnlyList<DiagnosticCodeInfo> First { get; } = [PrintReachedByRoute, LogOutsideWebProgram, LogValueWrong];

    public static IReadOnlyList<DiagnosticCodeInfo> Second { get; } = [LogLineWrong, PersonalLogged, PersonalMarkWrong];

    public static IReadOnlyList<DiagnosticCodeInfo> Third { get; } = [FrameworkTableUsed, SharedLineNotApproved];
}
