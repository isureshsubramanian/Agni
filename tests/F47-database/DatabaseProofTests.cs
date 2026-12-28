using Agni.Cache;
using Agni.Core;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Runtime;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.TestRunner;

namespace Agni.Tests.DatabaseGroup;

internal static class DatabaseProofTests
{
    private const string Range = "type Age = Int where value >= 0 and value <= 150\n\n";

    private static readonly (string Label, string Source, string Promise, bool Proved)[] Claims =
    [
        ("a constant beside a read is still proved", "fn f() -> Int\n    ensures result == 2\n{\n    let a = stored()\n    return 2\n}\n", "ensures result == 2", true),
        ("a value checked with an if is known", "fn f() -> Int\n    ensures result >= 0\n{\n    let a = stored()\n    if a < 0 {\n        return 0\n    }\n    return a\n}\n", "ensures result >= 0", true),
        ("a checked range type rule is known", Range + "fn f() -> Int\n    ensures result <= 150\n{\n    match Age.from(stored()) {\n        Ok(a) => { return a }\n        Err(e) => { return 0 }\n    }\n}\n", "ensures result <= 150", true),
        ("a range type rule says no more than it says", Range + "fn f() -> Int\n    ensures result <= 149\n{\n    match Age.from(stored()) {\n        Ok(a) => { return a }\n        Err(e) => { return 0 }\n    }\n}\n", "ensures result <= 149", false),
        ("a list has at most 'most' items", "fn f() -> List<Int>\n    ensures result.length <= 10\n{\n    return rows(10)\n}\n", "ensures result.length <= 10", true),
        ("the same limit given as a parameter", "fn f(n: Int) -> List<Int>\n    requires n >= 0\n    ensures result.length <= n\n{\n    let xs = rows(n)\n    return xs\n}\n", "ensures result.length <= n", true),
        ("the number of rows is within the limit", "fn f() -> Int\n    ensures 0 <= result and result <= 7\n{\n    return row_count(7)\n}\n", "ensures 0 <= result and result <= 7", true),
        ("a list is not shorter than the limit allows", "fn f() -> List<Int>\n    ensures result.length <= 9\n{\n    return rows(10)\n}\n", "ensures result.length <= 9", false),
        ("a row need not exist", "fn f() -> List<Int>\n    ensures result.length >= 1\n{\n    return rows(10)\n}\n", "ensures result.length >= 1", false),
        ("the limit need not be reached", "fn f() -> List<Int>\n    ensures result.length == 10\n{\n    return rows(10)\n}\n", "ensures result.length == 10", false),
        ("no limit, nothing known", "fn f() -> List<Int>\n    ensures result.length <= 1_000_000\n{\n    return all_rows()\n}\n", "ensures result.length <= 1_000_000", false),
        ("a limit below zero gives no fact", "fn f(n: Int) -> List<Int>\n    ensures result.length <= n\n{\n    return rows(n)\n}\n", "ensures result.length <= n", false),
        ("a stored number has no sign", "fn f() -> Int\n    ensures result >= 0\n{\n    return stored()\n}\n", "ensures result >= 0", false),
        ("a value in a row is unknown", "fn f() -> Int\n    ensures result >= 0\n{\n    let xs = rows(3)\n    if xs.length > 0 {\n        return xs[0]\n    }\n    return 0\n}\n", "ensures result >= 0", false),
        ("two reads may differ", "fn f() -> Bool\n    ensures result\n{\n    let a = stored()\n    let b = stored()\n    return a == b\n}\n", "ensures result", false),
        ("two reads of a text may differ", "fn f() -> Bool\n    ensures result\n{\n    let a = stored_text()\n    let b = stored_text()\n    return a == b\n}\n", "ensures result", false),
        ("two lists may differ in length", "fn f() -> Bool\n    ensures result\n{\n    let a = rows(5)\n    let b = rows(5)\n    return a.length == b.length\n}\n", "ensures result", false),
        ("two calls of one function may differ", "fn load() -> Int {\n    return stored()\n}\n\nfn f() -> Bool\n    ensures result\n{\n    return load() == load()\n}\n", "ensures result", false),
        ("a change need not change one row", "fn f() -> Int\n    ensures result == 1\n{\n    return changed()\n}\n", "ensures result == 1", false),
        ("the number of a change has no known sign", "fn f() -> Int\n    ensures result >= 0\n{\n    return changed()\n}\n", "ensures result >= 0", false),
        ("the number of change_many is unknown", "fn f() -> Int\n    ensures result == 3\n{\n    let xs = [1, 2, 3]\n    return changed_many()\n}\n", "ensures result == 3", false),
        ("a save may fail", "fn f() -> Bool\n    ensures not result\n{\n    return change_failed()\n}\n", "ensures not result", false),
        ("a save may work", "fn f() -> Bool\n    ensures result\n{\n    return change_failed()\n}\n", "ensures result", false),
        ("a value may be missing", "fn f() -> Bool\n    ensures not result\n{\n    return is_none()\n}\n", "ensures not result", false),
        ("a saved value may be read back differently", "fn f(n: Int) -> Bool\n    ensures result\n{\n    let c = changed()\n    let back = stored()\n    return back == n\n}\n", "ensures result", false),
        ("a read in a loop differs each time", "fn f() -> Bool\n    ensures result\n{\n    let first = stored()\n    var same = true\n    for i in 0..3 {\n        if stored() != first {\n            same = false\n        }\n    }\n    return same\n}\n", "ensures result", false),
        ("lists read in a loop are not one list", "fn f() -> Int\n    ensures result <= 4\n{\n    var total = 0\n    for i in 0..3 {\n        let xs = rows(4)\n        total = xs.length\n        if total > 2 {\n            return total + 1\n        }\n    }\n    return total\n}\n", "ensures result <= 4", false),
        ("a read after an if differs from the one in it", "fn f() -> Int\n    ensures result == 0\n{\n    if stored() == 0 {\n        return stored()\n    }\n    return 0\n}\n", "ensures result == 0", false),
    ];

    private static readonly int[] Limited = [10, 10, 11];

    [Test]
    private static Task Claims_about_stored_data(CancellationToken cancellationToken)
    {
        var wrong = new List<string>();
        foreach ((string label, string source, string promise, bool proved) in Claims)
        {
            VerificationReport report = Verifier.Verify(DatabaseProofKit.Program(source), cancellationToken);
            PromiseVerdict verdict = ProvedKit.Promise(report, "f", promise);
            if (verdict.Proved != proved)
            {
                wrong.Add(label + ": " + (verdict.Proved ? "Proved" : "not sure, " + verdict.Reason));
            }
        }

        Check.Equal(string.Empty, string.Join("\n", wrong), "claims with the wrong answer");
        VerificationReport plain = Verifier.Verify(DatabaseProofKit.Program("fn f() -> Int\n    ensures result >= 0\n{\n    return stored()\n}\n"), cancellationToken);
        Check.Contains("it depends on what a database or another store gives", ProvedKit.Promise(plain, "f", "ensures result >= 0").Reason);
        return Task.CompletedTask;
    }

    [Test]
    private static async Task Database_functions_are_not_run(CancellationToken cancellationToken)
    {
        const string Source = "fn load(n: Int) -> Int\n    ensures result >= 0\n{\n    return stored()\n}\n\nfn over(n: Int) -> Int\n    ensures result >= 0\n{\n    return load(n) - 1\n}\n\ntest \"reads\" {\n    assert load(1) == 1\n}\n";
        CoreProgram program = DatabaseProofKit.Program(Source);
        CoreProgram given = DatabaseProofKit.WithDatabaseParameter(
            CoreKit.Lower("fn load(d: Int, n: Int) -> Int\n    ensures result >= 0\n{\n    return n\n}\n", "database.agni"), "load");
        (CoreProgram Program, string[] Functions)[] cases = [(program, ["load", "over"]), (given, ["load"])];
        foreach ((CoreProgram each, string[] functions) in cases)
        {
            GeneratedReport generated = await GeneratedTests.RunAsync(each, new GeneratedTestOptions(), null, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<ExampleFunction> examples = await ExampleCases.MakeAsync(each, cancellationToken).ConfigureAwait(false);
            VerificationReport bounded = await BoundedChecks.VerifyAsync(each, 3, runMain: true, cancellationToken).ConfigureAwait(false);
            VerificationReport searched = await Counterexamples.VerifyAsync(each, runMain: true, cancellationToken).ConfigureAwait(false);
            foreach (string function in functions)
            {
                Holds(HandleUse.NotRun, generated.Functions.Single(f => string.Equals(f.Name, function, StringComparison.Ordinal)).ToString()!, function + " in generated tests");
                Holds(HandleUse.NotRun, examples.Single(f => string.Equals(f.Name, function, StringComparison.Ordinal)).Reason, function + " in examples");
                PromiseVerdict limited = ProvedKit.Promise(bounded, function, "ensures result >= 0");
                Check.True(!limited.Proved && limited.Counterexample is null, function + " has no verdict from bounded checking");
                Holds(Limits.DatabaseNotFollowed, limited.Reason, function + " in bounded checking");
                PromiseVerdict open = ProvedKit.Promise(searched, function, "ensures result >= 0");
                Check.True(!open.Proved && open.Counterexample is null, function + " has no counterexample");
                Holds(HandleUse.NotRun, open.Reason, function + " in the counterexample search");
            }
        }
    }

    [Test]
    private static Task The_cache_key_holds_the_limit(CancellationToken cancellationToken)
    {
        string[] keys = [.. Limited.Select(most =>
        {
            CoreProgram program = DatabaseProofKit.Program("fn f() -> List<Int>\n    ensures result.length <= 20\n{\n    return rows(" + most + ")\n}\n");
            Obligation wanted = Verifier.Verify(program, cancellationToken).Results.Single(static r => r.Obligation.Kind == ObligationKind.Ensures).Obligation;
            return CacheKey.Of(wanted.Goal.Text, [.. wanted.Assumptions.Select(static a => a.Text)]).Hex;
        })];
        Check.Equal(keys[0], keys[1], "the same limit gives the same key");
        Check.True(keys[1] != keys[2], "another limit gives another key");
        return Task.CompletedTask;
    }

    [Test]
    private static async Task Only_test_runs_use_the_test_database(CancellationToken cancellationToken)
    {
        const string Source = "fn main() {\n    print(\"run\")\n}\n\ntest \"passes\" {\n    print(\"in\")\n    assert true\n}\n\ntest \"stops\" {\n    print(\"in\")\n    assert false\n}\n";
        CoreProgram program = CoreKit.Lower(Source, "database.agni");
        foreach ((string? test, bool expected) in new (string?, bool)[] { ("passes", true), ("stops", true), (null, false) })
        {
            using var output = new WatchingWriter();
            _ = test is null
                ? await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false)
                : await CoreInterpreter.RunTestAsync(program, test, output, null, cancellationToken).ConfigureAwait(false);
            Check.Equal(expected, output.Seen, "test database while running " + (test ?? "main"));
            Check.True(!LibraryTests.IsActive, "the test database is off after " + (test ?? "main"));
        }

        using CodeGenKit kit = CodeGenKit.Open("database-tests");
        ProgramFiles run = await kit.CompileOrFailAsync(Source, "ran.agni", cancellationToken).ConfigureAwait(false);
        TestBuild build = await AgniTestCompiler.CompileAsync(
            Source, "tested.agni", Path.Combine(kit.Folder, "tests"), TargetProfiles.Default, ProcessRun.DotnetRoot()!, WriterKit.RuntimeLibraryPath, cancellationToken).ConfigureAwait(false);
        foreach ((string path, bool expected) in new[] { (run.ProgramPath, false), (build.Files!.ProgramPath, true) })
        {
            Check.True(!Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "Agni.*.dll")
                .Any(static file => Path.GetFileName(file) is "Agni.Sql.dll" or "Agni.Sqlite.dll" or "Agni.Postgres.dll" or "Agni.SqlServer.dll"), "programs without database calls do not ship the library");
            byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            Check.Equal(expected, bytes.AsSpan().IndexOf("LibraryTests"u8) >= 0, "the test database in " + Path.GetFileName(path));
        }

        foreach ((string index, int code) in new[] { ("0", 0), ("1", 70) })
        {
            ProcessResult tested = await ProcessRun.RunAsync(
                ProcessRun.DotnetPath(), [build.Files!.ProgramPath], kit.Folder, new Dictionary<string, string?> { [CodeGenTests.SelectorVariable] = index }, cancellationToken).ConfigureAwait(false);
            Check.Equal(code, tested.ExitCode, "exit code of test " + index + ": " + tested.Error);
        }
    }

    private static void Holds(string expected, string actual, string where) =>
        Check.True(actual.Contains(expected, StringComparison.Ordinal), where + ": " + actual);

    private sealed class WatchingWriter : StringWriter
    {
        public bool? Seen { get; private set; }

        public override void Write(string? value)
        {
            Seen = LibraryTests.IsActive;
            base.Write(value);
        }

        public override void Write(char value)
        {
            Seen = LibraryTests.IsActive;
            base.Write(value);
        }
    }
}
