using System.Text.Json;
using Agni.Cli;
using Agni.Obligations;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static class VerifyOptionsTests
{
    private const string AllProved = "fn two() -> Int\n    ensures result == 2\n{\n    return 1 + 1\n}\n";

    private const string NoCaller = "fn half(n: Int) -> Int\n    requires n >= 0\n{\n    return n / 2\n}\n";

    private const string Values =
        "fn apply(f: fn(Int) -> Int, v: Int) -> Int {\n    return f(v)\n}\n\n"
        + "fn main() {\n    let k = [1, 2, 3].length\n    let g = fn(x: Int) -> Int { return x + k }\n    let c = [4, 5].length\n    print(\"{apply(g, 4) * c}\")\n}\n";

    [Test]
    private static Task Verify_progress_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("progress timing and cleanup", Progress_waits_then_prints_at_most_a_few_times_a_second_and_clears_its_line),
                ("progress suppressed", Progress_is_never_shown_for_json_or_output_that_is_not_the_terminal),
            ],
            cancellationToken);

    private static async Task Progress_waits_then_prints_at_most_a_few_times_a_second_and_clears_its_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        TimeSpan now = TimeSpan.Zero;
        using var error = new StringWriter();
        var progress = new VerifyProgress(error, () => now, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(250));
        progress.Report(string.Empty, new ProofProgress(1, 120));
        now = TimeSpan.FromSeconds(1.9);
        progress.Report(string.Empty, new ProofProgress(10, 120));
        Check.Equal(string.Empty, error.ToString(), "nothing before 2 seconds");
        now = TimeSpan.FromSeconds(2);
        progress.Report(string.Empty, new ProofProgress(40, 120));
        now = TimeSpan.FromSeconds(2.1);
        progress.Report(string.Empty, new ProofProgress(41, 120));
        Check.Equal("\rchecked 40 of 120 checks...", error.ToString(), "one line, then nothing within a quarter second");
        now = TimeSpan.FromSeconds(2.3);
        progress.Report(VerifyProgress.BoundedStage, new ProofProgress(3, 9));
        Check.True(progress.Shown, "a line is shown");
        progress.Finish();
        string written = error.ToString();
        Check.Contains("\rbounded pass: checked 3 of 9 checks...", written);
        Check.True(written.EndsWith("\r" + new string(' ', "bounded pass: checked 3 of 9 checks...".Length) + "\r", StringComparison.Ordinal), "the line is cleared: " + written);
        Check.True(!progress.Shown, "nothing is left on the line");
        Check.Equal("checked 5 of 9 checks (algebra solver)...", VerifyProgress.Line(string.Empty, new ProofProgress(5, 9) { Solving = true }), "the line says when the algebra solver is working");
    }

    private static async Task Progress_is_never_shown_for_json_or_output_that_is_not_the_terminal(CancellationToken cancellationToken)
    {
        await Task.Yield();
        using var error = new StringWriter();
        Check.True(VerifyProgress.ForTerminal(error, json: false) is null, "a captured writer gets no progress");
        Check.True(VerifyProgress.ForTerminal(Console.Error, json: true) is null, "--json gets no progress");
    }

    [Test]
    private static async Task Verify_json_gives_every_entry_a_stable_id(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("d292-ids");
        await kit.WriteAsync("values.agni", Values, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "values.agni", "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement[] entries = [.. document.RootElement.GetProperty("arithmetic").EnumerateArray(), .. document.RootElement.GetProperty("promises").EnumerateArray()];
        Check.True(entries.Length > 0, "there are entries");
        foreach (JsonElement entry in entries)
        {
            Check.True(entry.TryGetProperty("id", out JsonElement id) && id.GetString() is { Length: > 0 }, "every entry has an id: " + entry);
        }

        JsonElement made = entries.First(static e => e.GetProperty("function").GetString() == "the function value made on line 7");
        Check.Equal("main.fn@7:13", made.GetProperty("id").GetString(), "a function value's id names its function and where it is made");
        if (made.TryGetProperty("counterexample", out JsonElement broken))
        {
            Check.Equal("main.fn@7:13", broken.GetProperty("id").GetString(), "the counterexample has the same id");
        }

        JsonElement named = entries.First(static e => e.GetProperty("function").GetString() == "main");
        Check.Equal("main", named.GetProperty("id").GetString(), "a named function's id is its name");
        Check.True(!result.Output.Contains('$', StringComparison.Ordinal), "no internal name in an id:\n" + result.Output);
    }

    [Test(TimeoutSeconds = 180)]
    private static Task Verify_all_proved_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("exit status", All_proved_fails_unless_everything_is_proved),
                ("functions that may never end", All_proved_names_functions_that_may_never_end),
                ("help text", The_help_of_verify_lists_all_proved),
                ("missing values, failures and .NET calls", Unwraps_and_dot_net_calls_are_reported),
            ],
            cancellationToken);

    private static async Task All_proved_fails_unless_everything_is_proved(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("d299-all-proved");
        await kit.WriteAsync("two.agni", AllProved, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("half.agni", NoCaller, cancellationToken).ConfigureAwait(false);
        ProcessResult proved = await kit.AgniAsync(cancellationToken, "verify", "two.agni", "--all-proved").ConfigureAwait(false);
        Check.Equal(0, proved.ExitCode, "everything is Proved. " + proved.Output + proved.Error);
        Check.True(!proved.Output.Contains(VerifyCommandText.NotAllProved, StringComparison.Ordinal), "no failure line");
        ProcessResult plain = await kit.AgniAsync(cancellationToken, "verify", "half.agni").ConfigureAwait(false);
        Check.Equal(0, plain.ExitCode, "without the option, no caller yet still exits 0. " + plain.Output);
        ProcessResult strict = await kit.AgniAsync(cancellationToken, "verify", "half.agni", "--all-proved").ConfigureAwait(false);
        Check.Equal(1, strict.ExitCode, "no caller yet fails --all-proved. " + strict.Output);
        Check.Contains(VerifyCommandText.NotAllProved, strict.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "verify", "half.agni", "--all-proved", "--json").ConfigureAwait(false);
        Check.Equal(1, json.ExitCode, "the JSON run has the same exit code");
        using (JsonDocument document = JsonDocument.Parse(json.Output))
        {
            Check.True(!document.RootElement.GetProperty("allProved").GetBoolean(), "allProved is false");
            Check.Equal(1, document.RootElement.GetProperty("exitCode").GetInt32(), "exitCode in JSON");
        }

        ProcessResult provedJson = await kit.AgniAsync(cancellationToken, "verify", "two.agni", "--json").ConfigureAwait(false);
        using JsonDocument provedDocument = JsonDocument.Parse(provedJson.Output);
        Check.True(provedDocument.RootElement.GetProperty("allProved").GetBoolean(), "allProved is true");
        ProcessResult bounded = await kit.AgniAsync(cancellationToken, "verify", "half.agni", "--all-proved", "--bounded", "4").ConfigureAwait(false);
        Check.Equal(1, bounded.ExitCode, "works with --bounded. " + bounded.Output);
    }

    private static async Task All_proved_names_functions_that_may_never_end(CancellationToken cancellationToken)
    {
        const string Main = "\nfn main() {\n    print(\"{f(1)}\")\n}\n";
        const string Forever = "fn forever() -> Seq<Int> {\n    while true {\n        yield 1\n    }\n}\n\nfn main() {\n    for n in forever() {\n        print(\"{n}\")\n    }\n}\n";
        using CliKit kit = CliKit.Open("all-proved-endless");
        foreach ((string label, string program, string? line) in ((string, string, string?)[])
            [
                ("a while loop", "fn f(n: Int) -> Int {\n    while true {\n    }\n    return n\n}\n" + Main, "not sure  f  always finishes at line 1, column 4"),
                ("a call of itself", "fn f(n: Int) -> Int {\n    return f(n)\n}\n" + Main, "not sure  f  always finishes at line 1, column 4"),
                ("a circle through a value", "fn apply(g: fn(Int) -> Int, n: Int) -> Int {\n    return g(n)\n}\n\nfn f(n: Int) -> Int {\n    return apply(f, n)\n}\n" + Main, "not sure  f  always finishes at line 5, column 4"),
                ("an endless sequence", Forever, "not sure  forever  always finishes at line 1, column 4"),
                ("a loop with decreases", "fn f(n: Int) -> Int {\n    var i = n\n    while i > 0\n        decreases i\n    {\n        i = i - 1\n    }\n    return i\n}\n" + Main, null),
                ("a function value that ends", "fn apply(g: fn(Int) -> Int, n: Int) -> Int {\n    return g(n)\n}\n\nfn same(n: Int) -> Int {\n    return n\n}\n\nfn f(n: Int) -> Int {\n    return apply(same, n)\n}\n" + Main, null),
                ("function values that can never meet", "fn on_text(f: fn(Text) -> Int) -> Int {\n    return f(\"hi\")\n}\n\nfn on_bool(g: fn(Bool) -> Int) -> Int {\n    return g(true)\n}\n\nfn measure(s: Text) -> Int {\n    return on_bool(fn(b: Bool) -> Int { if b { s.length } else { 0 } })\n}\n\nfn main() {\n    print(\"{on_text(measure)}\")\n}\n", null),
                ("a circle over two kinds of function values", "fn on_text(f: fn(Text) -> Int) -> Int {\n    return f(\"hi\")\n}\n\nfn on_bool(g: fn(Bool) -> Int) -> Int {\n    return g(true)\n}\n\nfn a(s: Text) -> Int {\n    return on_bool(b)\n}\n\nfn b(x: Bool) -> Int {\n    return on_text(a)\n}\n\nfn main() {\n    print(\"{a(\"x\")}\")\n}\n", "not sure  a  always finishes at line 9, column 4"),
                ("a sequence that ends", Forever.Replace("while true", "for i in 0..3", StringComparison.Ordinal), null),
            ])
        {
            await kit.WriteAsync("end.agni", program, cancellationToken).ConfigureAwait(false);
            ProcessResult strict = await kit.AgniAsync(cancellationToken, "verify", "end.agni", "--all-proved").ConfigureAwait(false);
            Check.Equal(line is null ? 0 : 1, strict.ExitCode, label + ": " + strict.Output + strict.Error);
            ProcessResult plain = await kit.AgniAsync(cancellationToken, "verify", "end.agni", "--json").ConfigureAwait(false);
            Check.Equal(0, plain.ExitCode, label + ": without the option it passes");
            using JsonDocument document = JsonDocument.Parse(plain.Output);
            Check.Equal(line is null, document.RootElement.GetProperty("allProved").GetBoolean(), label + ": allProved");
            Check.Equal(line is null, document.RootElement.GetProperty("mayNotFinish").GetArrayLength() == 0, label + ": mayNotFinish");
            if (line is not null)
            {
                Check.Contains(line, strict.Output);
                Check.Contains(VerifyCommandText.NotAllProved, strict.Output);
            }
        }
    }

    private static async Task Unwraps_and_dot_net_calls_are_reported(CancellationToken cancellationToken)
    {
        const string Main = "\nfn main() {\n    print(\"x\")\n}\n";
        const string Parse = "foreign \"System.Int32\" {\n    fn Parse(s: Text) -> Int\n}\n\nfn f(s: Text) -> Int {\n    return Parse(s)\n}\n";
        const string Big = "foreign \"System.Math\" {\n    fn BigMul(a: Int, b: Int) -> Result<Int, ForeignError>\n}\n\nfn f(a: Int) -> Result<Int, ForeignError> {\n    if a > 2147483647 or a < -2147483648 {\n        return Ok(0)\n    }\n    return BigMul(a, 2)\n}\n";
        using CliKit kit = CliKit.Open("unwraps-and-net");
        foreach ((string label, string program, string? line, int plainCode, int strictCode) in ((string, string, string?, int, int)[])
            [
                ("a missing value", "fn f(x: Int?) -> Int {\n    return x.unwrap()\n}\n", "Broken    f  x.unwrap() finds a value at line 2, column 14", 1, 1),
                ("a value checked first", "fn f(x: Int?) -> Int {\n    if x == None {\n        return 0\n    }\n    return x.unwrap()\n}\n", "Proved    f  x.unwrap() finds a value at line 5, column 14", 0, 0),
                ("a value taken away", "fn f(y: Int?) -> Int {\n    var x: Int? = Some(1)\n    x = y\n    return x.unwrap()\n}\n", "Broken    f  x.unwrap() finds a value at line 4, column 14", 1, 1),
                ("a failure", "fn f(x: Result<Int, Text>) -> Int {\n    return x.unwrap()\n}\n", "Broken    f  x.unwrap() never meets a failure at line 2, column 14", 1, 1),
                ("a branched function keeps its proofs", "fn f(" + string.Join(", ", Enumerable.Range(0, 9).Select(static i => "b" + i + ": Bool")) + ", x: Int?) -> Int\n    requires x != None\n    ensures result >= 0\n{\n    var t = 0\n" + string.Concat(Enumerable.Range(0, 9).Select(static i => "    if b" + i + " {\n        t += " + i + "\n    }\n")) + string.Concat(Enumerable.Range(0, 6).Select(static i => "    let y" + i + " = x.unwrap()\n")) + "    return t\n}\n", "Proved    f  ensures result >= 0", 0, 1),
                ("a risky .NET call among many paths", "foreign \"System.Math\" {\n    fn BigMul(a: Int, b: Int) -> Result<Int, ForeignError>\n}\n\nasync fn f(bad: Bool, b0: Bool, b1: Bool, b2: Bool, b3: Bool, b4: Bool, b5: Bool, b6: Bool, xs: List<Int>) -> Int\n    requires xs.length > 0\n{\n    var t = 0\n    var y = 1\n    if bad {\n        y = 5000000000\n    }\n    let z = y\n    if b0 {\n        t += 0\n    }\n    if b1 {\n        t += 1\n    }\n    if b2 {\n        t += 2\n    }\n    if b3 {\n        t += 3\n    }\n    if b4 {\n        t += 4\n    }\n    if b5 {\n        t += 5\n    }\n    if b6 {\n        t += 6\n    }\n    let r = await parallel for q in xs { [BigMul(z, 1), BigMul(z, 1), BigMul(z, 1)] }\n    let v0 = r[0].length\n    let v1 = r[0].length\n    let v2 = r[0].length\n    let v3 = r[0].length\n    let v4 = r[0].length\n    return t\n}\n", "not sure  f  .NET call System.Math.BigMul at line 35, column 43 may stop the program", 0, 1),
                ("a division after too many paths", "fn share(t: Text, people: Int) -> Int {\n    var n = 1\n    if t.contains(\"a\") {\n        n = 2\n    }\n    if t.contains(\"b\") {\n        n = 2\n    }\n    if t.contains(\"c\") {\n        n = 2\n    }\n    if t.contains(\"d\") {\n        n = 2\n    }\n    if t.contains(\"e\") {\n        n = 2\n    }\n    if t.contains(\"f\") {\n        n = 2\n    }\n    if t.contains(\"g\") {\n        n = 2\n    }\n    if t.contains(\"h\") {\n        n = 2\n    }\n    if t.contains(\"i\") {\n        n = 2\n    }\n    if t.contains(\"j\") {\n        n = 2\n    }\n    if t.contains(\"k\") {\n        n = 2\n    }\n    return n / people\n}\n", "not sure  share  '/' at line 36, column 14 cannot overflow or divide by zero", 0, 1),
                ("an interface call among too many paths", "interface Shape {\n    fn part(z: Int) -> Int\n        requires z > 0\n}\n\nrecord Tile: Shape {\n    side: Int\n\n    fn part(z: Int) -> Int {\n        return 100 / z\n    }\n}\n\nfn good(s: Shape) -> Int {\n    return s.part(5)\n}\n\nfn busy(s: Shape, n: Int) -> Int {\n    var x = 0\n    if n > 3 {\n        x = 1\n    }\n    if n > 6 {\n        x = 2\n    }\n    if n > 9 {\n        x = 3\n    }\n    if n > 12 {\n        x = 4\n    }\n    if n > 15 {\n        x = 5\n    }\n    if n > 18 {\n        x = 6\n    }\n    if n > 21 {\n        x = 7\n    }\n    if n > 24 {\n        x = 8\n    }\n    if n > 27 {\n        x = 9\n    }\n    if n > 30 {\n        x = 10\n    }\n    if n > 33 {\n        x = 11\n    }\n    if n > 36 {\n        x = 12\n    }\n    print(\"{x}\")\n    return s.part(n)\n}\n\nfn one(t: Tile) -> Int {\n    return good(t)\n}\n\nfn two(t: Tile) -> Int {\n    return busy(t, 0)\n}\n", "not sure  Tile.part  requires z > 0 (from Shape)", 0, 1),
                ("an exit code too big", "async fn main() -> Int {\n    return 300\n}\n", "Broken    main  the exit code is 0 to 255 at line 1, column 10", 1, 1),
                ("an exit code nobody promised", "fn code(n: Int) -> Int\n    requires n >= 0\n{\n    return n\n}\n\nfn main() -> Int {\n    return code(300)\n}\n", "Broken    main  the exit code is 0 to 255 at line 7, column 4", 1, 1),
                ("an exit code with a promise", "fn code(n: Int) -> Int\n    requires n >= 0\n    ensures result < 256 and result >= 0\n{\n    return n % 256\n}\n\nfn main() -> Int {\n    return code(300)\n}\n", "Proved    main  the exit code is 0 to 255 at line 8, column 4", 0, 0),
                ("a fixed exit code", "fn main() -> Int {\n    return 255\n}\n", null, 0, 0),
                ("an exit code after too many paths", "fn code(n: Int) -> Int {\n    return n\n}\n\nfn main() -> Int {\n    let n = code(0)\n    var x = 0\n    if n > 3 {\n        x = 1\n    }\n    if n > 6 {\n        x = 2\n    }\n    if n > 9 {\n        x = 3\n    }\n    if n > 12 {\n        x = 4\n    }\n    if n > 15 {\n        x = 5\n    }\n    if n > 18 {\n        x = 6\n    }\n    if n > 21 {\n        x = 7\n    }\n    if n > 24 {\n        x = 8\n    }\n    if n > 27 {\n        x = 9\n    }\n    if n > 30 {\n        x = 10\n    }\n    if n > 33 {\n        x = 11\n    }\n    if n > 36 {\n        x = 12\n    }\n    return x\n}\n", "not sure  main  the exit code is 0 to 255 at line 5, column 4", 0, 1),
                ("unwraps beside an exit code on many paths", "fn b(t: Text) -> Text {\n    return t\n}\n\nfn main() -> Int {\n    let t = b(\"abc\")\n    let o: Int? = Some(3)\n    var x = 0\n    if t.contains(\"a\") {\n        x = 1\n    }\n    if t.contains(\"b\") {\n        x = 2\n    }\n    if t.contains(\"c\") {\n        x = 3\n    }\n    if t.contains(\"d\") {\n        x = 4\n    }\n    if t.contains(\"e\") {\n        x = 5\n    }\n    if t.contains(\"f\") {\n        x = 6\n    }\n    if t.contains(\"g\") {\n        x = 7\n    }\n    if t.contains(\"h\") {\n        x = 8\n    }\n    if t.contains(\"i\") {\n        x = 9\n    }\n    if t.contains(\"j\") {\n        x = 10\n    }\n    let u0 = o.unwrap()\n    let u1 = o.unwrap()\n    return x\n}\n", "Proved    main  o.unwrap() finds a value at line 39, column 16", 0, 0),
                ("a sure success", "fn f(n: Int) -> Int {\n    let x: Result<Int, Text> = Ok(n)\n    return x.unwrap()\n}\n", "Proved    f  x.unwrap() never meets a failure at line 3, column 14", 0, 0),
                ("a parallel item", "async fn f(x: Int?) -> Int {\n    let (a, b) = await parallel { x.unwrap(), 2 }\n    return a\n}\n", "Broken    f  x.unwrap() finds a value at line 2, column 37", 1, 1),
                ("a .NET call that may fail", Parse, "not sure  f  .NET call System.Int32.Parse at line 6, column 12 may stop the program", 0, 1),
                ("a .NET call that gives a Result", Parse.Replace("-> Int", "-> Result<Int, ForeignError>", StringComparison.Ordinal), null, 0, 0),
                ("a number that fits the .NET call", Big, null, 0, 0),
                ("a number one too big for the .NET call", Big.Replace("2147483647", "2147483648", StringComparison.Ordinal), "not sure  f  .NET call System.Math.BigMul at line 9, column 12 may stop the program", 0, 1),
            ])
        {
            await kit.WriteAsync("take.agni", program.Contains("fn main()", StringComparison.Ordinal) ? program : program + Main, cancellationToken).ConfigureAwait(false);
            ProcessResult plain = await kit.AgniAsync(cancellationToken, "verify", "take.agni").ConfigureAwait(false);
            Check.Equal(plainCode, plain.ExitCode, label + ": " + plain.Output + plain.Error);
            ProcessResult strict = await kit.AgniAsync(cancellationToken, "verify", "take.agni", "--all-proved").ConfigureAwait(false);
            Check.Equal(strictCode, strict.ExitCode, label + " with --all-proved: " + strict.Output + strict.Error);
            Check.True(line is null ? !strict.Output.Contains(".NET", StringComparison.Ordinal) : strict.Output.Contains(line, StringComparison.Ordinal), label + ": " + strict.Output);
            if (program.Contains("fn main()", StringComparison.Ordinal))
            {
                ProcessResult saved = await kit.AgniAsync(cancellationToken, "verify", "take.agni", "--save").ConfigureAwait(false);
                Check.Equal(plainCode, saved.ExitCode, label + " with --save: " + saved.Output + saved.Error);
            }
        }
    }

    private static async Task The_help_of_verify_lists_all_proved(CancellationToken cancellationToken)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AgniCommandLine.RunAsync(["verify", "--help"], output, error, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, "help exits 0. " + error);
        Check.Contains("--all-proved", output.ToString());
    }
}

internal static class VerifyCommandText
{
    public const string NotAllProved = "Not everything is Proved, so --all-proved fails.";
}
