using Agni.Core;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class CheckedValueRunTests
{
    private static readonly string Values = CheckedValuesKit.Sample("values");

    [Test]
    private static async Task Compiled_code_converts_compares_and_orders_checked_values(CancellationToken cancellationToken)
    {
        using ValueProgram code = await ValueProgram.Compile("values_run", Values, cancellationToken).ConfigureAwait(false);
        (string Function, object?[] Inputs, object Expected)[] rows =
        [
            ("day", ["2026-12-25"], "day 2026-12-25"),
            ("day", ["2027-02-29"], "the text is not a real day written as YYYY-MM-DD, such as 2026-12-25"),
            ("day", ["2026-12-25\n"], "the text is not a real day written as YYYY-MM-DD, such as 2026-12-25"),
            ("mail", ["ann@example.com"], "known"),
            ("mail", ["bo@example.com"], "other bo@example.com"),
            ("mail", ["bo"], "the text is not an email address such as name@example.com"),
            ("order", ["2026-12-25", "2027-01-01"], "2026-12-25 first"),
            ("order", ["2027-01-01", "2026-12-25"], "2026-12-25 first"),
            ("order", ["2026-12-25", "2026-12-25"], "same"),
            ("sooner", ["2026-12-25T10:30:00Z", "2026-12-25T10:30:01Z"], true),
            ("sooner", ["2026-12-25T10:30:01Z", "2026-12-25T10:30:00Z"], false),
            ("header", ["text/plain"], "header text/plain"),
            ("file", ["notes/a.txt"], "file notes/a.txt"),
        ];
        foreach ((string function, object?[] inputs, object expected) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(expected, code.Call(function, inputs), function + " " + string.Join(", ", inputs));
        }

        Check.True(WebValueChecks.Fits((string)code.Call("clock")!, WebValueChecks.Moment), "now() gives a Moment");
        (string Function, string Input)[] refused =
        [
            ("order", "2027-02-29"),
            ("header", "a\r\nb"),
            ("file", "../etc/passwd"),
        ];
        foreach ((string function, string input) in refused)
        {
            object?[] inputs = function == "order" ? [input, "2026-12-25"] : [input];
            ContainedStop? stopped = await ContainedWork.Run(() =>
            {
                code.Call(function, inputs);
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            Check.Contains("does not fit", stopped?.Message ?? "the call went through");
        }

        Type trip = code.Parameter("trip");
        Type days = trip.GetConstructors().Single().GetParameters()[0].ParameterType;
        Type mark = code.Parameter("mark");
        (string Function, Func<string, object?> Given)[] nested =
        [
            ("trip", text => Made(trip, Listed(days, text), new AgniNone<string>())),
            ("trip", text => Made(trip, Listed(days, "2026-12-25"), new AgniSome<string>(text))),
            ("mark", text => Made(mark.GetNestedType("Day") ?? mark.Assembly.GetTypes().Single(t => t.BaseType == mark && t.Name.Contains("Day", StringComparison.Ordinal)), text)),
        ];
        foreach ((string function, Func<string, object?> given) in nested)
        {
            Check.Contains("2028-02-29", (string)code.Call(function, given("2028-02-29"))!);
            ContainedStop? stopped = await ContainedWork.Run(() =>
            {
                code.Call(function, given("2027-02-29"));
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            Check.Contains("Date", stopped?.Message ?? function + " let a wrong day in");
        }
    }

    private static object Made(Type type, params object?[] fields) => type.GetConstructors().Single().Invoke(fields);

    private static object Listed(Type type, string text)
    {
        object list = Activator.CreateInstance(type, 1L)!;
        type.GetMethod("Add")!.Invoke(list, [text]);
        return list;
    }

    [Test]
    private static async Task Json_reads_and_writes_checked_values_and_reports_wrong_ones(CancellationToken cancellationToken)
    {
        using ValueProgram code = await ValueProgram.Compile("values_json", Values, cancellationToken).ConfigureAwait(false);
        (string Function, string Input, string Expected)[] rows =
        [
            ("signup", """{"email": "ann@example.com", "born": "2000-02-29", "password": "pw"}""", "ann@example.com 2000-02-29"),
            ("signup", """{"email": "ann", "born": "2001-02-29", "password": "pw"}""",
                "[JsonProblem(place: \"email\", message: \"must be an email address such as name@example.com\"), JsonProblem(place: \"born\", message: \"must be a real day written as YYYY-MM-DD, such as 2026-12-25\")]"),
            ("signup", """{"email": "ann@example.com", "born": 20001225, "password": "pw"}""", "place: \"born\""),
            ("visit", "/orders/12", """{"page":"/orders/12","at":"2026-12-25T10:30:00Z","back":"https://example.com/a"}"""),
            ("visit", "//evil.example.com", "the text is not a path inside this site, such as /orders/12"),
            ("visit_again", """{"page":"/a","at":"2026-12-25T10:30:00Z","back":null}""", "/a 2026-12-25T10:30:00Z None"),
            ("visit_again", """{"page":"/a","at":"2026-12-25T10:30:00Z","back":"http://example.com"}""", "place: \"back\", message: \"must be an outside https address"),
        ];
        foreach ((string function, string input, string expected) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Contains(expected, (string)code.Call(function, input)!);
        }
    }

    [Test]
    private static async Task Programs_keep_their_own_types_and_functions_named_like_the_new_ones(CancellationToken cancellationToken)
    {
        string own = CheckedValuesKit.Sample("values-own");
        using ValueProgram code = await ValueProgram.Compile("values_own", own, cancellationToken).ConfigureAwait(false);
        const string Mine = "x 4 7 2026-12-25T10:30:00Z SettingsError(problems: [\"a\", \"b\"]) [SettingsError(problems: [\"a\", \"b\"])]";
        Check.Equal(Mine, code.Call("mine", 4L));
        CoreRunResult interpreted = await CoreInterpreter.CallAsync(SettingsKit.Lowered(own), "mine", [4L], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(Mine, interpreted.StopMessage ?? interpreted.Value);
        using ValueProgram members = await ValueProgram.Compile("values_members", CheckedValuesKit.Sample("values-members"), cancellationToken).ConfigureAwait(false);
        Check.Equal("14 3 5 8 6", members.Call("plain", 3L, 2L));
        const string Shadowing = "fn late(due: Int, now: Int) -> Bool {\n    return due < now\n}\n\nfn main() {\n    let now = 4\n    print(\"{late(3, now: now)}\")\n}\n";
        Check.Equal("", await CheckedValuesKit.ErrorCodes(Shadowing, cancellationToken).ConfigureAwait(false));
        Check.Equal("", await CheckedValuesKit.ErrorCodes(own, cancellationToken).ConfigureAwait(false));
    }
}
