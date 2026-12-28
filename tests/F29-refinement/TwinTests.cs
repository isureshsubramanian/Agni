using System.Text.Json;
using Agni.Core;
using Agni.Kernel;
using Agni.Kernel.Second;
using Agni.Obligations;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Refinement;

internal static class TwinTests
{
    private static readonly string Intent = new string('/', 2) + " Implements the operation for this module.\n";

    private static readonly string AbsSimple = Fixture(4, "simple.agni");

    private static readonly string AbsFast = Fixture(4, "fast.agni");

    private static readonly string ContainsSimple = Fixture(2, "simple.agni");

    private static readonly string ContainsFast = Fixture(2, "fast.agni");

    private static readonly string PowerSimple = Fixture(3, "simple.agni");

    private static readonly string PowerFast = Fixture(3, "fast.agni");

    private const string LoopSum = "pub fn sum_to(n: Int) -> Int\n    requires n >= 0 and n <= 5\n{\n    var s = 0\n    for i in 0..n {\n        s += i + 1\n    }\n    return s\n}";
    private const string FormulaSum = "pub fn sum_to(n: Int) -> Int {\n    return n * (n + 1) / 2\n}";
    private const string CountUp = "pub fn count_up(n: Int) -> Seq<Int>\n    requires n >= 0 and n <= 10\n{\n    for i in 0..n {\n        yield i\n    }\n}";
    private const string CountSame = "pub fn count_up(n: Int) -> Seq<Int> {\n    var i = 0\n    while i < n\n        decreases n - i\n    {\n        yield i\n        i += 1\n    }\n}";
    private const string CountOneMore = "pub fn count_up(n: Int) -> Seq<Int> {\n    for i in 0..n + 1 {\n        yield i\n    }\n}";

    private const string NestedSequence = "pub fn answer() -> Seq<Seq<Int>> { yield inner() }\nfn inner() -> Seq<Int> { yield 1 }";

    private const string MutualSimple = "pub fn sum_to(n: Int) -> Int\n    requires 0 <= n and n <= 5\n{\n    var s = 0\n    for i in 0..n {\n        s += i + 1\n    }\n    return s\n}\n";

    private static readonly string MutualFast = "refines simple\n"
        + Intent + "lemma up_even(n: Int)\n    requires n >= 0 and n <= 5\n    ensures n + 1 > 0\n    decreases n\n{\n    if n > 0 {\n        up_odd(n - 1)\n    }\n}\n\n"
        + Intent + "lemma up_odd(n: Int)\n    requires n >= 0 and n <= 5\n    ensures n + 1 > 0\n    decreases n\n{\n    if n > 0 {\n        up_even(n - 1)\n    }\n}\n\n"
        + Intent + "lemma wrap(n: Int)\n    requires n >= 0 and n <= 5\n    ensures n + 1 > 0\n{\n    up_even(n)\n}\n\n"
        + Intent + "pub fn sum_to(n: Int) -> Int {\n    wrap(n)\n    return n * (n + 1) / 2\n}\n";

    private const string SameMut = "pub fn update(mut n: Int) { n = 2 }";
    private const string DifferentMut = "pub fn update(mut n: Int) { n = 3 }";

    private const string KeepDecimal = "pub fn keep(x: Float) -> Float { return x }";
    private const string KeepWithoutSign = "pub fn keep(x: Float) -> Float { return x + 0.0 }";
    private const string PlusZero = "pub fn zero() -> Float { return 0.0 }";
    private const string MinusZero = "pub fn zero() -> Float { return -0.0 }";
    private const string ReadingType = "pub record Reading { value_read: Float }\n";
    private static readonly string KeepReading = ReadingType + Intent + "pub fn keep(x: Float, mut last: Float) -> Result<Reading?, Text> { last = x\n return Ok(Some(Reading(value_read: x))) }";
    private const string KeepSameReading = "pub fn keep(x: Float, mut last: Float) -> Result<simple.Reading?, Text> { last = x\n return Ok(Some(simple.Reading(value_read: x))) }";
    private const string KeepOtherReading = "pub fn keep(x: Float, mut last: Float) -> Result<simple.Reading?, Text> { last = x + 0.0\n return Ok(Some(simple.Reading(value_read: x))) }";
    private const string SimpleZeroLoop = "pub fn zero(x: Int) -> Float\n    ensures result == 0.0\n{\n    for i in 0..1 {}\n    return 0.0\n}";
    private const string FastMinusZero = "pub fn zero(x: Int) -> Float { return -0.0 }";

    [Test(TimeoutSeconds = 180)]
    private static Task Verify_twins(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("R2 bounded binary search", token => VerifyAsync(ContainsSimple, ContainsFast, "Bounded", token, "--bounded", "6")),
                ("R3 power", token => VerifyAsync(PowerSimple, PowerFast, null, token)),
                ("R4 nearest counterexample", AbsAsync),
                ("arithmetic in an old value of the simple file is listed at the function", OldArithmeticAsync),
                ("a broken inherited promise stays Broken when compiled and is saved", InheritedSaveAsync),
                ("mut parameter without a result", token => VerifyAsync(SameMut, DifferentMut, "Broken", token)),
                ("mut parameter as well as a result", token => VerifyAsync(
                    "pub fn update(mut n: Int) -> Int { n = 2\n return 0 }",
                    "pub fn update(mut n: Int) -> Int { n = 3\n return 0 }", "Broken", token)),
                ("all proved includes equal twins", token => VerifyAsync(SameMut, SameMut, "Proved", token, "--all-proved")),
                ("all proved includes open twins", token => VerifyAsync(
                    "pub fn answer() -> Int { while false {}\n return 0 }",
                    "pub fn answer() -> Int { return 0 }", "not sure", token, "--all-proved")),
                ("R1 loop and formula", SumAsync),
                ("a NaN answer matches a NaN answer", token => VerifyAsync(KeepDecimal, KeepDecimal, "Proved", token)),
                ("two NaN answers made in different ways match", token => VerifyAsync(
                    "pub fn none(x: Float) -> Float\n    requires x.is_nan()\n{\n    return x\n}", "pub fn none(x: Float) -> Float { return -x }", "Proved", token)),
                ("0.0 and -0.0 are different answers", token => SignOfZeroAsync(PlusZero, MinusZero, "-0.0 and 0.0 (the sign of zero counts)", token)),
                ("a lost sign of zero is found from the input", token => SignOfZeroAsync(KeepDecimal, KeepWithoutSign, "0.0 and -0.0 (the sign of zero counts)", token)),
                ("a decimal inside a record, option and result matches itself", token => VerifyAsync(KeepReading, KeepSameReading, "Proved", token)),
                ("the sign of zero counts in a mut parameter beside a record result", token => SignOfZeroAsync(
                    KeepReading, KeepOtherReading, "0.0 and -0.0 (the sign of zero counts)", token)),
                ("the sign of zero counts inside a list", token => SignOfZeroAsync(
                    "pub fn zeros() -> List<Float> { return [1.0, 0.0] }", "pub fn zeros() -> List<Float> { return [1.0, -0.0] }", "-0.0 and 0.0 (the sign of zero counts)", token)),
                ("a decimal list given back unchanged matches itself", token => VerifyAsync(
                    "pub fn same(xs: List<Float>) -> List<Float> { return xs }", "pub fn same(xs: List<Float>) -> List<Float> { return xs }", "Proved", token)),
                ("a different map result can remain open in verification", token => VerifyAsync(
                    "pub fn answer() -> Map<Text, Int> { return [\"key\": 1] }",
                    "pub fn answer() -> Map<Text, Int> { return [\"key\": 2] }", "not sure", token)),
                ("an ordinary equality lemma does not settle the sign of zero", DecimalLemmaAsync),
                ("a mut record of the simple module is confirmed when compiled", token => SignOfZeroAsync(
                    ReadingType + Intent + "pub fn reset(mut last: Reading) { last.value_read = 0.0 }",
                    "pub fn reset(mut last: simple.Reading) { last.value_read = -0.0 }", "-0.0 and 0.0 (the sign of zero counts)", token)),
                ("a list of options of records of the simple module is confirmed when compiled", token => VerifyAsync(
                    ReadingType + Intent + "pub fn size(all: List<Reading?>) -> Int { return all.length }",
                    "pub fn size(all: List<simple.Reading?>) -> Int { return 0 }", "Broken", token, "--compiled")),
                ("a value written only in the simple function is tried", token => VerifyAsync(
                    "pub fn keep(x: Float) -> Float { return if x == 7.125 { 7.0 } else { x } }", KeepDecimal, "Broken", token, "--compiled")),
                ("a value written only in a helper of the simple function is tried", token => VerifyAsync(
                    "pub fn keep(x: Float) -> Float { return odd(x) }\n\nfn odd(x: Float) -> Float { return if x == 7.125 { 7.0 } else { x } }", KeepDecimal, "Broken", token)),
                ("a decimal compared with a nested field is tried", token => VerifyAsync(
                    ReadingType + "pub record Box { reading: Reading }\n" + Intent + "pub fn answer(b: Box) -> Int { return 0 }",
                    "pub fn answer(b: simple.Box) -> Int { return if b.reading.value_read == -7.125 { 1 } else { 0 } }",
                    "Broken", token, "--compiled")),
                ("a value written in both twins is no difference", token => VerifyAsync(
                    "pub fn keep(x: Float) -> Float { return if x == 7.125 { 7.0 } else { x } }",
                    "pub fn keep(x: Float) -> Float { return if x == 7.125 { 7.0 } else { x } }", "Proved", token)),
                ("a bound past every loop of both twins is Proved", token => VerifyAsync(LoopSum, FormulaSum, "Proved", token, "--bounded", "6")),
                ("a refused comparison certificate blocks promotion", token => CheckPromotionEvidenceAsync(ObligationKind.Twin, missing: false, token)),
                ("a refused safety certificate in a private callee blocks promotion", token => CheckPromotionEvidenceAsync(ObligationKind.InnerCheck, missing: false, token)),
                ("a missing comparison certificate blocks promotion", token => CheckPromotionEvidenceAsync(ObligationKind.Twin, missing: true, token)),
                ("a refused proof step supporting comparison blocks promotion", token => CheckPromotionEvidenceAsync(ObligationKind.ProofStep, missing: false, token)),
                ("a comparison can rely on repeated instances of a proof step", token => VerifyAsync(
                    "pub fn answer() -> Int { for i in 0..2 {}\n return 0 }",
                    "pub fn answer() -> Int { for i in 0..2 { calc { i == i } }\n return 0 }",
                    "Proved", token, "--bounded", "2")),
                ("lemmas that call each other behind a twin are Proved on a clean and a warm run", async token =>
                {
                    using CliKit kit = await OpenAsync(MutualSimple, MutualFast, token).ConfigureAwait(false);
                    var cacheOn = new Dictionary<string, string?>(CliKit.NoModelEnvironment, StringComparer.Ordinal) { ["CI"] = null };
                    foreach (string run in (string[])["clean", "warm"])
                    {
                        ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Tooling.Agni.Program, "verify", "fast.agni", "--json", "--bounded", "6"],
                            kit.Folder, cacheOn, token).ConfigureAwait(false);
                        using JsonDocument json = JsonDocument.Parse(result.Output);
                        Check.Equal("Proved", Twin(json).GetProperty("verdict").GetString(), run + " run: " + result.Output + result.Error);
                        Check.True(Directory.EnumerateFiles(Path.Combine(kit.Folder, ".agni", "cache")).Any(), run + " run: the proof cache holds certificates");
                    }
                }),
                ("a bound inside the simple twin's loop stays Bounded", async token =>
                {
                    JsonElement twin = await VerifyAsync(LoopSum, FormulaSum, "Bounded", token, "--bounded", "3").ConfigureAwait(false);
                    string reason = twin.GetProperty("reason").GetString()!;
                    Check.Contains("the two versions are not compared while the program runs", reason);
                    Check.True(!reason.Contains("still checked when the program runs", StringComparison.Ordinal), reason);
                }),
                ("a cutoff in a private callee prevents a full twin proof", async token =>
                {
                    await VerifyAsync(
                        "pub fn answer() -> Int { return 0 }",
                        "pub fn answer() -> Int { check_rounds()\n return 0 }\nfn check_rounds() { for i in 0..3 { assert i < 2 } }",
                        "Bounded", token, "--bounded", "1").ConfigureAwait(false);
                }),
                ("a public sequence function cannot have a twin in 1.0 (bounded)", token => RefusedAsync(CountUp, CountSame, token)),
                ("a public nested sequence function cannot have a twin in 1.0", token => RefusedAsync(NestedSequence, NestedSequence, token)),
                ("a public sequence function cannot have a twin in 1.0", token => RefusedAsync(CountUp, CountOneMore, token)),
            ], cancellationToken);

    private static async Task CheckPromotionEvidenceAsync(ObligationKind kind, bool missing, CancellationToken cancellationToken)
    {
        const string Simple = "pub fn answer() -> Int { for i in 0..1 {}\n return 0 }";
        string supportingStep = kind == ObligationKind.ProofStep ? "calc { 0 == 0 }\n " : string.Empty;
        string fast = "pub fn answer() -> Int { check_value(0)\n " + supportingStep
            + "return 0 }\nfn check_value(i: Int)\n    requires i >= 0\n{ assert i >= 0 }";
        using CliKit kit = await OpenAsync(Simple, fast, cancellationToken).ConfigureAwait(false);
        CheckedProgram checkedProgram = await ProgramLoader.LoadAsync(Path.Combine(kit.Folder, "fast.agni"), cancellationToken).ConfigureAwait(false);
        Check.True(!checkedProgram.HasErrors, string.Join("\n", checkedProgram.AllDiagnostics.Select(static diagnostic => diagnostic.Message)));
        CoreProgram program = CoreLowering.Lower(checkedProgram);
        VerificationReport plain = Verifier.Verify(program, cancellationToken);
        Check.True(!plain.Promises.Single(static p => p.IsTwin).Proved, "the twin needs bounded verification");
        BoundedRun run = BoundedVerifier.Verify(program, 1, cancellationToken);
        PromiseVerdict promoted = BoundedVerifier.Merge(program, plain, run).Promises.Single(static p => p.IsTwin);
        Check.True(promoted.Proved, promoted.Reason);

        List<ObligationResult> results = [.. run.Report.Results];
        int index = results.FindIndex(result => result.Obligation.Kind == kind && result.Proved);
        Check.True(index >= 0, "the bounded run has a proved " + kind + " obligation");
        ObligationResult original = results[index];
        string? certificate = null;
        if (!missing)
        {
            string proof = original.Certificate!.TrimEnd('\n');
            int last = proof.Count(static c => c == '\n');
            certificate = FormattableString.Invariant($"""
                {proof}
                {last + 1} assume : (and (<= 0 sc1_x) (<= sc1_x 0))
                {last + 2} and-elim #{last + 1} : (<= 0 sc1_x)
                {last + 3} and-elim #{last + 1} : (<= sc1_x 0)
                {last + 4} cases #{last + 2} #{last + 3} : (or true sc1_opaque)
                {last + 5} close #{last + 1} #{last} : (not (and (<= 0 sc1_x) (<= sc1_x 0)))
                {last + 6} and-intro #{last} #{last} : (and false false)
                {last + 7} and-elim #{last + 6} : false
                """);
            string goal = original.Obligation.Goal.Text;
            string[] assumptions = [.. original.Obligation.Assumptions.Select(static a => a.Text)];
            KernelResult first = ProofKernel.Check(goal, assumptions, certificate);
            Check.True(first.IsAccepted, first.Reason);
            SecondResult second = SecondChecker.Check(goal, assumptions, certificate, ProofKernel.DefaultStepBudget);
            Check.True(!second.Accepted, second.Reason);
            Check.Equal(last + 4, second.Step);
            Check.Equal("Expression is not evaluable.", second.Reason);
        }

        results[index] = original with { Certificate = certificate };
        BoundedRun changed = run with { Report = run.Report with { Results = results } };
        PromiseVerdict twin = BoundedVerifier.Merge(program, plain, changed).Promises.Single(static p => p.IsTwin);
        Check.True(twin.IsBounded, twin.Reason);
        Check.Equal(1, twin.Bound);
        string expected = kind switch
        {
            ObligationKind.Twin => "twin comparison certificate",
            ObligationKind.InnerCheck => "twin safety certificate",
            _ => "a supporting proof step failed",
        };
        Check.Contains(expected, twin.Reason);
    }

    [Test]
    private static Task Generate_twins(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("R2 binary search", token => GeneratedAsync(ContainsSimple, ContainsFast, "tested", token)),
                ("a promise with match when T is Nothing", async token =>
                {
                    const string Body = "handle<T>(r: Result<T, Text>, x: Int) -> Int";
                    using CliKit kit = await OpenAsync("pub fn " + Body + "\n    requires match r {\n        Ok(_) => x >= 0\n        Err(_) => false\n    }\n    ensures result == x\n{\n    return x\n}\n", "pub fn " + Body + " {\n    return x\n}\n", token).ConfigureAwait(false);
                    await kit.WriteAsync("main.agni", "use fast\n\nfn main() {\n    let saved: Result<Nothing, Text> = Ok()\n    print(\"{fast.handle(saved, 10)}\")\n}\n", token).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(token, "run", "main.agni").ConfigureAwait(false);
                    Check.Equal("10\n", result.Output, result.Error);
                }),
                ("old of the simple module when T is Nothing", async token =>
                {
                    const string Head = "pub fn handle<A>(r: Result<A, Text>, mut n: Int) -> Int\n    ensures ";
                    const string Body = "\n{\n    let was = n\n    n += 1\n    return was\n}\n";
                    using CliKit kit = await OpenAsync(Head + "result == old(n)" + Body, Head + "result <= 100" + Body, token).ConfigureAwait(false);
                    await kit.WriteAsync("main.agni", "use fast\n\nfn main() {\n    let ok: Result<Nothing, Text> = Ok()\n    var n = 3\n    print(\"{fast.handle(ok, mut n)}\")\n}\n", token).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(token, "run", "main.agni").ConfigureAwait(false);
                    Check.Equal("3\n", result.Output, result.Error);
                }),
                ("a refining file with its own main runs", async token =>
                {
                    const string Same = "pub fn same(n: Int) -> Int {\n    return n\n}\n";
                    using CliKit kit = await OpenAsync(Same, Same + "\nfn main() {\n    print(\"{same(4)}\")\n}\n", token).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(token, "run", "fast.agni").ConfigureAwait(false);
                    Check.Equal("4\n", result.Output, result.Error);
                }),
                ("each twin gets its own keeper", async token =>
                {
                    const string Up = "pub fn up(c: types.Counter) -> Int {\n    with c {\n        c.n = c.n % 100 + 1\n        return c.n\n    }\n}\n";
                    using CliKit kit = await OpenAsync(Up, Up, token).ConfigureAwait(false);
                    await kit.WriteAsync("types.agni", Intent + "pub keeper Counter {\n    var n: Int\n}\n", token).ConfigureAwait(false);
                    foreach (string file in (string[])["simple.agni", "fast.agni"])
                    {
                        string text = await File.ReadAllTextAsync(Path.Combine(kit.Folder, file), token).ConfigureAwait(false);
                        await kit.WriteAsync(file, file[0] == 'f' ? text.Replace("refines simple", "refines simple\nuse types", StringComparison.Ordinal) : "use types\n\n" + text, token).ConfigureAwait(false);
                    }

                    ProcessResult result = await kit.AgniAsync(token, "test", "fast.agni", "--generated").ConfigureAwait(false);
                    Check.Equal(0, result.ExitCode, result.Output + result.Error);
                    Check.DoesNotContain("BROKEN", result.Output);
                }),
                ("R4 shrinks and only saves on request", SaveAsync),
                ("mut parameter difference", token => GeneratedAsync(SameMut, DifferentMut, "broken", token)),
                ("checks both return and mutable arguments", token => GeneratedAsync(
                    "pub fn update(mut n: Int) -> Int { n = 2\n return 0 }",
                    "pub fn update(mut n: Int) -> Int { n = 2\n return 1 }", "broken", token)),
                ("refines dependency is tested", DependencyAsync),
                ("NaN inputs given back by both agree", token => GeneratedAsync(KeepDecimal, KeepDecimal, "tested", token)),
                ("maps with the same pairs in different orders agree", token => GeneratedAsync(
                    "pub fn answer(n: Int) -> Map<Text, Int> { return [\"red\": n, \"blue\": 2] }",
                    "pub fn answer(n: Int) -> Map<Text, Int> { return [\"blue\": 2, \"red\": n] }", "tested", token)),
                ("sets with the same items in different orders agree", token => GeneratedAsync(
                    "pub fn answer() -> Set<Int> { return Set([1, 2, 1]) }",
                    "pub fn answer() -> Set<Int> { return Set([2, 1]) }", "tested", token)),
                ("a different map value reports both values and the input", token => GeneratedAsync(
                    "pub fn answer(n: Int) -> Map<Text, Int> { return [\"key\": n % 2] }",
                    "pub fn answer(n: Int) -> Map<Text, Int> { return [\"key\": n % 2 + 1] }", "broken", token,
                    "map value at \"key\": 1 and 0", "0")),
                ("a different set item reports the unmatched members", token => GeneratedAsync(
                    "pub fn answer() -> Set<Int> { return Set([1, 2]) }",
                    "pub fn answer() -> Set<Int> { return Set([1, 3]) }", "broken", token,
                    "set item 3 is only in the refining answer")),
                ("maps and sets inside a record, result, option and list are compared", token => GeneratedAsync(
                    "pub record Box { items: List<Map<Text, Set<Int>>> }\n" + Intent
                        + "pub fn answer() -> Result<Box?, Text> { return Ok(Some(Box(items: [[\"key\": Set([1])]]))) }",
                    "pub fn answer() -> Result<simple.Box?, Text> { return Ok(Some(simple.Box(items: [[\"key\": Set([2])]]))) }",
                    "broken", token, "map value at \"key\"; set item 2 is only in the refining answer")),
                ("mut map outputs are compared", token => GeneratedAsync(
                    "pub fn reset(mut counts: Map<Text, Int>) { counts = [:] }",
                    "pub fn reset(mut counts: Map<Text, Int>) { counts = [\"key\": 1] }",
                    "broken", token, "map key \"key\" is only in the refining answer")),
                ("map values keep the twin rules for the sign of zero", token => GeneratedAsync(
                    "pub fn answer() -> Map<Int, Float> { return [1: 0.0] }",
                    "pub fn answer() -> Map<Int, Float> { return [1: -0.0] }",
                    "broken", token, "map value at 1: -0.0 and 0.0 (the sign of zero counts)")),
                ("NaN map values agree", token => GeneratedAsync(
                    "pub fn answer(n: Float) -> Map<Int, Float> { return [1: n] }",
                    "pub fn answer(n: Float) -> Map<Int, Float> { return [1: if n.is_nan() { -n } else { n }] }", "tested", token)),
                ("a saved map difference repeats in a written test", async token =>
                {
                    using CliKit kit = await OpenAsync(
                        "pub fn answer() -> Map<Text, Int> { return [\"red\": 1, \"blue\": 2] }",
                        "pub fn answer() -> Map<Text, Int> { return [\"blue\": 2, \"red\": 3] }", token).ConfigureAwait(false);
                    ProcessResult saved = await kit.AgniAsync(token, "test", "fast.agni", "--generated", "--save").ConfigureAwait(false);
                    Check.Contains("saved as the test", saved.Output);
                    ProcessResult repeated = await kit.AgniAsync(token, "test", "fast.agni").ConfigureAwait(false);
                    Check.Equal(1, repeated.ExitCode, repeated.Output + repeated.Error);
                    Check.Contains("assert failed", repeated.Output);
                }),
                ("saving a Float map difference gives the reason", async token =>
                {
                    using CliKit kit = await OpenAsync(
                        "pub fn answer() -> Map<Int, Float> { return [1: 0.0] }",
                        "pub fn answer() -> Map<Int, Float> { return [1: -0.0] }", token).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(token, "test", "fast.agni", "--generated", "--save").ConfigureAwait(false);
                    Check.Equal(1, result.ExitCode, result.Output + result.Error);
                    Check.Contains("map value at 1: -0.0 and 0.0", result.Output);
                    Check.Contains("not saved: the generated comparison ignores map and set order and uses twin Float equality", result.Output);
                }),
                ("a saved twin test avoids imported module names", async token =>
                {
                    using CliKit kit = await OpenAsync(SameMut, DifferentMut, token).ConfigureAwait(false);
                    await kit.WriteAsync("fast_input_n.agni", "pub type Qty = Int where value >= 0\n", token).ConfigureAwait(false);
                    string fast = Path.Combine(kit.Folder, "fast.agni");
                    await kit.WriteAsync("fast.agni", (await File.ReadAllTextAsync(fast, token).ConfigureAwait(false))
                        .Replace("refines simple", "refines simple\nuse fast_input_n", StringComparison.Ordinal), token).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(token, "verify", "fast.agni", "--save").ConfigureAwait(false);
                    Check.Equal(1, result.ExitCode, result.Output + result.Error);
                    Check.Contains("verify failing input", await File.ReadAllTextAsync(fast, token).ConfigureAwait(false));
                }),
                ("a saved test names the simple module's record", SaveRecordAsync),
                ("the sign of zero is a difference", token => GeneratedAsync(PlusZero, MinusZero, "broken", token)),
                ("generated tests refuse a public sequence twin in 1.0", token => RefusedAsync(CountUp, CountOneMore, token, "test")),
                ("generated tests refuse a public nested sequence twin in 1.0", token => RefusedAsync(NestedSequence, NestedSequence, token, "test")),
                ("generated tests refuse a public sequence twin with the same items in 1.0", token => RefusedAsync(CountUp, CountSame, token, "test")),
            ], cancellationToken);

    private static async Task SumAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(Fixture(1, "simple.agni"), Fixture(1, "fast.agni"), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("sums.proof.agni", Fixture(1, "sums.proof.agni"), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "sums.proof.agni", "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        Check.Equal("Proved", Twin(json).GetProperty("verdict").GetString(), result.Output + result.Error);
    }

    private static async Task AbsAsync(CancellationToken cancellationToken)
    {
        JsonElement twin = await VerifyAsync(AbsSimple, AbsFast, "Broken", cancellationToken, "--compiled").ConfigureAwait(false);
        JsonElement inputs = twin.GetProperty("counterexample").GetProperty("inputs");
        Check.Equal("0", inputs[0].GetProperty("value").GetString());
        Check.Equal("1", inputs[1].GetProperty("value").GetString());
    }

    private static async Task SignOfZeroAsync(string simple, string fast, string shown, CancellationToken cancellationToken)
    {
        JsonElement twin = await VerifyAsync(simple, fast, "Broken", cancellationToken, "--compiled").ConfigureAwait(false);
        Check.Contains("give different answers: " + shown, twin.GetProperty("counterexample").GetProperty("stop").GetString()!);
    }

    private static async Task DecimalLemmaAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(SimpleZeroLoop, FastMinusZero, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("zeros.proof.agni", "use fast\nuse simple\n\nlemma same_zero(x: Int)\n    ensures fast.zero(x) == simple.zero(x)\n{\n    let a = fast.zero(x)\n    let b = simple.zero(x)\n    assert a == b\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "zeros.proof.agni", "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        Check.Equal("Broken", Twin(json).GetProperty("verdict").GetString(), result.Output + result.Error);
    }

    private static async Task InheritedSaveAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(
            "pub fn cap(n: Int, limit: Int) -> Int\n    requires limit >= 0 and limit <= 1000\n    requires n >= -1000 and n <= 1000\n    ensures result <= limit\n{\n    if n > limit {\n        return limit\n    }\n    return n\n}",
            "pub fn cap(n: Int, limit: Int) -> Int {\n    if n > limit + 1 {\n        return limit\n    }\n    return n\n}",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "fast.agni", "--save", "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement inherited = json.RootElement.GetProperty("promises").EnumerateArray()
            .Single(p => p.GetProperty("text").GetString() == "ensures result <= limit (from simple)");
        Check.Equal("Broken", inherited.GetProperty("verdict").GetString(), result.Output + result.Error);
        Check.Contains("test \"cap verify failing input\"", await File.ReadAllTextAsync(Path.Combine(kit.Folder, "fast.agni"), cancellationToken).ConfigureAwait(false));
    }

    private static async Task OldArithmeticAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(
            "pub fn bump(mut n: Int, k: Int)\n    requires n >= 0 and n <= 100 and k >= 0 and k <= 10\n    ensures old(100 / k) >= 0\n{\n    n = n + k\n}",
            "pub fn bump(mut n: Int, k: Int) {\n    n += k\n}", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "fast.agni").ConfigureAwait(false);
        Check.Contains("fast.bump  '/' at fast.agni, line ", result.Output);
        Check.DoesNotContain("fast.bump  '/' at simple.agni", result.Output);
    }

    private static async Task<JsonElement> VerifyAsync(string simple, string fast, string? expected, CancellationToken cancellationToken, params string[] options)
    {
        using CliKit kit = await OpenAsync(simple, fast, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, ["verify", "fast.agni", "--json", .. options]).ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement twin = Twin(json);
        string verdict = twin.GetProperty("verdict").GetString()!;
        if (expected is null)
        {
            Check.True(verdict is "Proved" or "not sure", result.Output);
        }
        else
        {
            Check.Equal(expected, verdict, result.Output + result.Error);
        }

        if (options.Contains("--all-proved"))
        {
            Check.Equal(expected == "Proved" ? 0 : 1, result.ExitCode, result.Output + result.Error);
        }

        return twin.Clone();
    }

    private static JsonElement Twin(JsonDocument json) => json.RootElement.GetProperty("promises").EnumerateArray()
        .Single(p => p.GetProperty("kind").GetString() == "twin");

    private static async Task GeneratedAsync(string simple, string fast, string expected, CancellationToken cancellationToken,
        string? difference = null, string? input = null)
    {
        using CliKit kit = await OpenAsync(simple, fast, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated", "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement twin = json.RootElement.GetProperty("functions").EnumerateArray().Single();
        Check.Equal(expected, twin.GetProperty("outcome").GetString(), result.Output + result.Error);
        Check.True(twin.GetProperty("inputsTried").GetInt32() > 0, result.Output);
        if (difference is not null)
        {
            Check.Contains(difference, twin.GetProperty("message").GetString()!);
            if (input is not null)
            {
                Check.Equal(input, twin.GetProperty("failingInput")[0].GetProperty("value").GetString());
            }
        }
    }

    private static async Task SaveAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(AbsSimple, AbsFast, cancellationToken).ConfigureAwait(false);
        string path = Path.Combine(kit.Folder, "fast.agni");
        string before = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        ProcessResult shown = await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, shown.ExitCode, shown.Output + shown.Error);
        Check.Contains("a = 0, b = 1", shown.Output);
        Check.Contains("not saved: it was found by checking fast.agni against the file it refines, and such failures are saved only when you ask: run 'agni test fast.agni --generated --save' to save it as a test", shown.Output);
        Check.Equal(before, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        ProcessResult saved = await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated", "--save").ConfigureAwait(false);
        Check.Contains("saved as the test", saved.Output);
        ProcessResult repeated = await kit.AgniAsync(cancellationToken, "test", "fast.agni").ConfigureAwait(false);
        Check.Equal(1, repeated.ExitCode, repeated.Output + repeated.Error);
        Check.Contains("assert failed", repeated.Output);
    }

    private static async Task SaveRecordAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(
            ReadingType + Intent + "pub fn reset(mut last: Reading) { last.value_read = 0.0 }",
            "pub fn reset(mut last: simple.Reading) { last.value_read = 1.0 }", cancellationToken).ConfigureAwait(false);
        ProcessResult saved = await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated", "--save").ConfigureAwait(false);
        Check.Contains("saved as the test", saved.Output);
        Check.Contains("var fast_input_last = simple.Reading(value_read: ", await File.ReadAllTextAsync(Path.Combine(kit.Folder, "fast.agni"), cancellationToken).ConfigureAwait(false));
        ProcessResult repeated = await kit.AgniAsync(cancellationToken, "test", "fast.agni").ConfigureAwait(false);
        Check.Contains("assert failed", repeated.Output);
    }

    private static async Task DependencyAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(SameMut, SameMut, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", "use fast\nfn main() {}", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "app.agni", "--generated").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        Check.Contains("fast.update", result.Output);
        Check.Contains("same answers as simple.update", result.Output);
    }

    internal static string Fixture(int sample, string file) =>
        File.ReadAllText(Path.Combine(Repo.Root, "tests", "F29-refinement", "Samples", $"R{sample}", file));

    private static string WithIntent(string source) => source.StartsWith(Intent, StringComparison.Ordinal) ? source : Intent + source;

    private static async Task RefusedAsync(string simple, string fast, CancellationToken cancellationToken, string command = "verify")
    {
        using CliKit kit = await OpenAsync(simple, fast, cancellationToken).ConfigureAwait(false);
        ProcessResult result = command == "test"
            ? await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated").ConfigureAwait(false)
            : await kit.AgniAsync(cancellationToken, "verify", "fast.agni").ConfigureAwait(false);
        Check.True(result.ExitCode != 0, result.Output + result.Error);
        Check.Contains("AGNI3565", result.Output + result.Error);
    }

    private static async Task<CliKit> OpenAsync(string simple, string fast, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open("twins");
        try
        {
            await kit.WriteAsync("simple.agni", WithIntent(simple), cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("fast.agni", fast.StartsWith("refines ", StringComparison.Ordinal) ? fast : "refines simple\n" + WithIntent(fast), cancellationToken).ConfigureAwait(false);
            return kit;
        }
        catch
        {
            kit.Dispose();
            throw;
        }
    }
}
