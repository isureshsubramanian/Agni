using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Trial8CliTests
{
    private const string TwoTypes =
        "type Copies = Int where value >= 0 and value <= 1000\ntype Day = Int where value >= 0 and value <= 100000\n\nfn main() {\n    print(\"hi\")\n}\n";

    [Test(FullGate = true)]
    private static Task Format_check_reports_first_difference(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("fmt check names the first line that differs", Fmt_check_names_the_first_line_that_differs),
                ("fmt check json carries the first difference", Fmt_check_json_carries_the_first_difference),
                ("first difference for EOF, line endings and BOM", The_first_difference_covers_the_end_of_the_file_line_endings_and_a_byte_order_mark),
                ("fmt check json carries the format version", ReviewCliMessageTests.Fmt_check_json_carries_the_format_version),
                ("formatter errors have structured diagnostics", Review11FoundTests.Formatter_errors_have_structured_diagnostics),
                ("format check errors have codes", Review11FoundTests.Format_check_errors_have_codes),
            ],
            cancellationToken);

    private static async Task Fmt_check_names_the_first_line_that_differs(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("fmt-check-first-line");
        await kit.WriteAsync("types.agni", TwoTypes, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "--check", "types.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(string.Empty, result.Output, "standard output");
        Check.Equal(
            "types.agni is not in the standard layout. Run 'agni fmt types.agni' to rewrite it.\n"
            + "types.agni:2: first line that differs from the standard layout:\n"
            + "  file has:     'type Day = Int where value >= 0 and value <= 100000'\n"
            + "  layout wants: (an empty line)\n",
            result.Error,
            "standard error");
    }

    private static async Task Fmt_check_json_carries_the_first_difference(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("fmt-check-first-line-json");
        await kit.WriteAsync("types.agni", TwoTypes, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "--check", "types.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement root = document.RootElement;
        Check.Equal("needs-formatting", root.GetProperty("status").GetString(), "status");
        Check.Equal("types.agni", root.GetProperty("file").GetString(), "existing file field");
        Check.True(!root.GetProperty("changed").GetBoolean(), "check leaves the file alone");
        JsonElement difference = root.GetProperty("firstDifference");
        Check.Equal("types.agni", difference.GetProperty("file").GetString(), "difference file");
        Check.Equal(2, difference.GetProperty("line").GetInt32(), "difference line");
        Check.Equal("type Day = Int where value >= 0 and value <= 100000", difference.GetProperty("fileHas").GetString(), "actual line");
        Check.Equal(string.Empty, difference.GetProperty("layoutWants").GetString(), "expected line");
    }

    private static async Task The_first_difference_covers_the_end_of_the_file_line_endings_and_a_byte_order_mark(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(
            "a.agni:3: first line that differs from the standard layout:\n  file has:     (the end of the file)\n  layout wants: 'fn b() {}'",
            LayoutDifference.First("a.agni", "fn a() {}\n\n", "fn a() {}\n\nfn b() {}", byteOrderMark: false),
            "end of the file");
        Check.Equal(
            "a.agni:1: this line ends differently from the others; the standard layout uses one kind of line ending.",
            LayoutDifference.First("a.agni", "fn a() {}\r\n", "fn a() {}\n", byteOrderMark: false),
            "line ending");
        Check.Equal(
            "a.agni:1: the last line needs a line break at its end.",
            LayoutDifference.First("a.agni", "fn a() {}", "fn a() {}\n", byteOrderMark: false),
            "last line break");
        Check.Equal(
            "a.agni:1: the file starts with a byte order mark, which the standard layout leaves out.",
            LayoutDifference.First("a.agni", "fn a() {}\n", "fn a() {}\n", byteOrderMark: true),
            "byte order mark");
    }

    [Test(FullGate = true)]
    private static Task Check_explains_when_to_run_verify(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("broken promise verification hint", Check_with_a_broken_promise_says_to_run_verify_for_the_inputs),
                ("check without a broken promise adds no verify line", Check_without_a_broken_promise_adds_no_verify_line),
            ],
            cancellationToken);

    private static async Task Check_with_a_broken_promise_says_to_run_verify_for_the_inputs(CancellationToken cancellationToken)
    {
        (string File, string Source, string Counts)[] rows =
        [
            ("less.agni", "fn less(n: Int) -> Int\n    ensures result > n\n{\n    return n - 1\n}\n\nfn main() {\n    print(\"{less(3)}\")\n}\n",
                "0 of 1 promise proved, 1 broken; 0 of 1 arithmetic check proved, 1 broken"),
            ("after.agni", "fn after(n: Int) -> Int\n    requires n >= 0 and n <= 100\n{\n    var i = 0\n    var t = 0\n    while i < n\n"
                + "        invariant 0 <= i and i <= n\n        invariant t <= 2\n        decreases n - i\n    {\n        i += 1\n        t += 1\n    }\n    return 100 / (n - 50)\n}\n",
                "0 of 1 promise proved; 2 of 4 arithmetic checks proved; 2 of 3 loop promises proved, 1 broken"),
            ("loop.agni", "fn count(n: Int) -> Int {\n    var i = 0\n    while i < 3\n        invariant i <= 2\n        decreases 3 - i\n    {\n        i += 1\n    }\n    return i + n\n}\n\nfn main() {\n    print(\"{count(1)}\")\n}\n",
                "1 of 2 arithmetic checks proved; 1 of 2 loop promises proved, 1 broken"),
        ];
        using CliKit kit = CliKit.Open("check-broken-hint");
        foreach ((string file, string source, string counts) in rows)
        {
            await kit.WriteAsync(file, source, cancellationToken).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(cancellationToken, "check", file).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, "exit code");
            Check.Contains(file + ": no errors.\n", result.Output);
            Check.Contains(
                "Promises: " + counts + ". agni verify gives the reasons.\n"
                + "Run 'agni verify " + file + "' to see the inputs that break them.\n",
                result.Output);
        }
    }

    private static async Task Check_without_a_broken_promise_adds_no_verify_line(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("check-proved-no-hint");
        await kit.WriteAsync("more.agni", "fn more(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result > n\n{\n    return n + 1\n}\n\nfn main() {\n    print(\"{more(3)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "check", "more.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        Check.Contains("Promises: 2 of 2 promises proved; 1 of 1 arithmetic check proved. agni verify gives the reasons.\n", result.Output);
        Check.DoesNotContain("to see the inputs", result.Output);
    }
}
