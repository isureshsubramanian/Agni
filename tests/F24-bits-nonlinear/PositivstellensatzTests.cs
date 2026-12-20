using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Agni.Algebra;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Prover;
using Agni.Tests.Bits;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using ProverTerm = Agni.Prover.Term;

namespace Agni.Tests.BitsNonLinear;

internal static class PositivstellensatzTests
{
    private const string Parrilo = "(<= 0 (+ (+ (+ (* 2 (* x (* x (* x x)))) (* 2 (* x (* x (* x y))))) (- 0 (* x (* x (* y y))))) (* 5 (* y (* y (* y y))))))";

    private const string Mix = "(+ (- (* p p) (* 3 (* p q))) (* 3 (* q q)))";

    private static readonly string[] MixBounds = ["(<= 0 p)", "(<= p 1000)", "(<= 0 q)", "(<= q 1000)"];

    [Test]
    private static async Task The_solver_samples_get_certificates_the_kernel_accepts_and_Motzkin_and_a_false_identity_do_not(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Name, string Goal, string[] Assumptions, AlgebraMethod Expected, string Rule)[] rows =
        [
            ("A1 chain", "(= z (* x (* x (* x x))))", ["(= y (* x x))", "(= z (* y y))"], AlgebraMethod.Linear, " plin "),
            ("A3 parabola", "(<= (* x (- 10 x)) 25)", [], AlgebraMethod.Quadratic, " sq "),
            ("A4 bowl", "(< 0 (+ (- (+ (+ (* 5 (* a a)) (* 2 (* a b))) (* 3 (* b b))) (* 4 a)) 6))", [], AlgebraMethod.Quadratic, " sq "),
            ("A5 Parrilo", Parrilo, [], AlgebraMethod.SumOfSquares, " sq "),
            ("A6 Cauchy", "(<= (* (+ (* a c) (* b d)) (+ (* a c) (* b d))) (* (+ (* a a) (* b b)) (+ (* c c) (* d d))))", [], AlgebraMethod.SumOfSquares, " sq "),
            ("A8 mix", "(<= 0 " + Mix + ")", MixBounds, AlgebraMethod.Quadratic, " sq "),
            ("A8 mix through result", "(<= 0 r)", [.. MixBounds, "(= r " + Mix + ")"], AlgebraMethod.SumOfSquares, " sq "),
            ("R14 Motzkin", "(<= (* 3 (* x (* x (* y y)))) (+ (+ (* x (* x (* x (* x (* y y))))) (* x (* x (* y (* y (* y y)))))) 1))", [], AlgebraMethod.None, ""),
            ("R15 false identity", "(= (* (+ a b) (+ a b)) (+ (* a a) (* b b)))", [], AlgebraMethod.None, ""),
        ];
        foreach ((string name, string goalText, string[] assumptionTexts, AlgebraMethod expected, string rule) in rows)
        {
            Formula goal = Read(goalText);
            Formula[] assumptions = [.. assumptionTexts.Select(Read)];
            var clock = Stopwatch.StartNew();
            AlgebraAttempt attempt = AlgebraProver.Prove(goal, assumptions, AlgebraLimits.Default, cancellationToken);
            clock.Stop();
            Check.True(clock.Elapsed < TimeSpan.FromSeconds(20), name + " finishes in time, took " + clock.Elapsed.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
            Check.Equal(expected, attempt.Method, name + " method; reason: " + attempt.Reason);
            if (expected == AlgebraMethod.None)
            {
                Check.True(!attempt.Found, name + " is never proved");
                continue;
            }

            Check.True(attempt.Found, name + " is proved: " + attempt.Reason);
            Check.Contains(rule, attempt.Certificate!);
            KernelResult verdict = ProofKernel.Check(goal.Text, [.. assumptions.Select(static a => a.Text)], attempt.Certificate!);
            Check.True(verdict.IsAccepted, name + " passes the kernel: " + verdict.Reason);
            AlgebraAttempt again = AlgebraProver.Prove(goal, assumptions, AlgebraLimits.Default, cancellationToken);
            Check.Equal(attempt.Certificate, again.Certificate, name + " gives the same certificate twice");
        }
    }

    [Test]
    private static async Task Each_method_alone_gives_a_kernel_checked_refutation_and_faults_or_limits_say_why_not(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Name, string[] Facts, AlgebraLimits Limits, AlgebraMethod Expected, string Reason)[] rows =
        [
            ("equations alone contradict", ["(= (* x y) 1)", "(= (* x (* x y)) (+ x 1))"], AlgebraLimits.Default, AlgebraMethod.Groebner, "proved"),
            ("A7 lower half by products of facts", ["(= (+ (* x x) (* y y)) 25)", "(<= 0 x)", "(<= 0 y)", "(<= (+ x y) 4)"], AlgebraLimits.Default, AlgebraMethod.Linear, "proved"),
            ("A7 upper half needs a square", ["(= (+ (* x x) (* y y)) 25)", "(<= 0 x)", "(<= 0 y)", "(<= 8 (+ x y))"], AlgebraLimits.Default, AlgebraMethod.SumOfSquares, "proved"),
            ("a square times a fact", ["(<= 0 (- 1 (* x x)))", "(< 1 (* x (* x (* x x))))"], AlgebraLimits.Default, AlgebraMethod.SumOfSquares, "proved"),
            ("x*x == 2 has real solutions", ["(= (* x x) 2)"], AlgebraLimits.Default, AlgebraMethod.None, "the numeric search points to no sum of squares of this shape"),
            ("seven unknowns", ["(< (+ (* a b) (+ (* c d) (+ (* e f) g))) 0)", "(<= 0 (* a b))", "(<= 0 (* c d))", "(<= 0 (* e f))", "(<= 0 g)"], AlgebraLimits.Default, AlgebraMethod.Linear, "proved"),
            ("eight unknowns", ["(< (+ (* a b) (+ (* c d) (+ (* e f) (* g h)))) 0)", "(<= 0 (* a b))", "(<= 0 (* c d))", "(<= 0 (* e f))", "(<= 0 (* g h))"], AlgebraLimits.Default, AlgebraMethod.Linear, "proved"),
            ("nine unknowns", ["(< (+ (* a b) (+ (* c d) (+ (* e f) (+ (* g h) i)))) 0)"], AlgebraLimits.Default, AlgebraMethod.None, "too many unknowns for the algebra solver: 9 (most 8)"),
            ("growing coefficients run out of Gröbner work units", ["(= (* a (* a (* b c))) (- (+ (* d e) (* 2 f)) 2))", "(= (* b (* b (* c d))) (- (+ (* e f) (* 3 a)) 3))", "(= (* c (* c (* d e))) (- (+ (* f a) (* 5 b)) 5))", "(= (* d (* d (* e f))) (- (+ (* a b) (* 7 c)) 7))", "(= (* e (* e (* f a))) (- (+ (* b c) (* 11 d)) 11))", "(= (* f (* f (* a b))) (- (+ (* c d) (* 13 e)) 13))", "(= (* a (* b (* c d))) (- (+ e (* f f)) 1))", "(= (* b (* c (* d e))) (- (+ f (* a a)) 1))", "(= (* c (* d (* e f))) (- (+ a (* b b)) 1))", "(= (* d (* e (* f a))) (- (+ b (* c c)) 1))", "(< a 0)"], AlgebraLimits.Default, AlgebraMethod.None, "the algebra solver ran out of steps"),
            ("no SDP iterations", ["(< (+ (* 2 (* x (* x (* x x)))) (* 3 (* y (* y (* y y))))) 0)"], AlgebraLimits.Default with { Sdp = SdpLimits.Default with { MaxIterations = 0 } }, AlgebraMethod.None, "the algebra solver ran out of steps"),
        ];
        foreach ((string name, string[] factTexts, AlgebraLimits limits, AlgebraMethod expected, string reason) in rows)
        {
            Formula[] facts = [.. factTexts.Select(Read)];
            AlgebraRefutation result = AlgebraCertificates.Refute(facts, limits, cancellationToken);
            Check.Equal(expected, result.Method, name + " method; reason: " + result.Reason);
            Check.Equal(reason, result.Reason, name + " reason");
            if (result.Found)
            {
                KernelResult verdict = ProofKernel.Check(Formula.False.Text, result.Assumptions, result.Certificate!);
                Check.True(verdict.IsAccepted, name + " passes the kernel: " + verdict.Reason);
            }
        }

        Formula[] parrilo = [Formula.Not(Read(Parrilo))];
        AlgebraProblem problem = AlgebraCertificates.Problem(parrilo)!;
        AlgebraSearch search = Positivstellensatz.Search(problem, AlgebraLimits.Default, cancellationToken);
        Check.True(search.Found && search.Certificate!.Holds(problem), "Parrilo's sum of squares is found and adds up");
        Check.Equal(ProofKernel.Header + "\n", AlgebraCertificates.Write(parrilo, search.Certificate!)[..(ProofKernel.Header.Length + 1)], "certificate header");
        Check.True(AlgebraCertificates.Check(parrilo, AlgebraCertificates.Write(parrilo, search.Certificate!)).IsAccepted, "the untouched certificate passes");
        PsatzPiece first = search.Certificate!.Pieces.First(static p => !p.Base.IsConstant);
        Poly planted = first.Base + Poly.FromTerm(first.Base.LeadingMonomial, Rational.One);
        PsatzCertificate tampered = search.Certificate with { Pieces = [.. search.Certificate.Pieces.Select(p => ReferenceEquals(p, first) ? p with { Base = planted } : p)] };
        Check.True(!tampered.Holds(problem), "R17: the planted change no longer adds up");
        KernelResult refused = AlgebraCertificates.Check(parrilo, AlgebraCertificates.Write(parrilo, tampered));
        Check.True(!refused.IsAccepted, "R17: the kernel refuses the planted fault");
    }

    [Test]
    private static async Task Verify_proves_the_solver_samples_and_says_why_not_with_a_reason_code_while_build_and_check_skip_level_two(CancellationToken cancellationToken)
    {
        string samples = await BitsKit.SampleAsync("solver", cancellationToken).ConfigureAwait(false) + "\n" + await BitsKit.SampleAsync("honest", cancellationToken).ConfigureAwait(false);
        CoreProgram program = CoreKit.Lower(samples, "f24.agni");
        var clock = Stopwatch.StartNew();
        VerificationReport verify = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
        clock.Stop();
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(30), "the samples verify in time, took " + clock.Elapsed.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
        VerificationReport check = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        VerificationReport build = Verifier.VerifyForBuild(program, cancellationToken);
        (string Function, string Promise, bool NeedsSolver)[] proved =
        [
            ("chain", "ensures z == x * x * x * x", true),
            ("expand", "ensures (a + b) * (a + b) == a * a + 2 * a * b + b * b", false),
            ("parabola", "ensures x * (10 - x) <= 25", true),
            ("bowl", "ensures 5 * a * a + 2 * a * b + 3 * b * b - 4 * a + 6 > 0", true),
            ("parrilo", "ensures 2 * x * x * x * x + 2 * x * x * x * y - x * x * y * y + 5 * y * y * y * y >= 0", true),
            ("cauchy", "ensures (a * c + b * d) * (a * c + b * d) <= (a * a + b * b) * (c * c + d * d)", true),
            ("circle", "ensures x + y >= 5 and x + y <= 7", false),
            ("mix", "ensures result >= 0", true),
            ("r11", "ensures (x * x * x - x) % 3 == 0", true),
        ];
        foreach ((string function, string promise, bool needsSolver) in proved)
        {
            ProvedKit.IsProved(verify, function, promise);
            Check.Equal(!needsSolver, ProvedKit.Promise(check, function, promise).Proved, function + ": agni check proves it only without the algebra solver");
            Check.Equal(!needsSolver, ProvedKit.Promise(build, function, promise).Proved, function + ": agni build proves it only without the algebra solver, as agni check does");
        }

        ProvedKit.AllOverflowsProved(verify, "mix");

        (string Function, string Promise, string Code)[] notSure =
        [
            ("r5", "ensures x * x > 0", "false-at-small-values"),
            ("r14", "ensures x * x * x * x * y * y + x * x * y * y * y * y + 1 >= 3 * x * x * y * y", "branch-out-of-steps"),
            ("r15", "ensures (a + b) * (a + b) == a * a + b * b", "false-at-small-values"),
            ("r18", "ensures x >= 0", "solver-out-of-steps"),
        ];
        foreach ((string function, string promise, string code) in notSure)
        {
            PromiseVerdict verdict = ProvedKit.Promise(verify, function, promise);
            Check.True(!verdict.Proved && !verdict.IsBroken, function + " is not sure: " + verdict.Reason);
            Check.Equal(code, Limits.CodeIn(verdict.Reason) ?? "", function + " reason code; reason: " + verdict.Reason);
        }

        foreach ((string function, string promise, string inputs, bool compareFirstReplay) in (ValueTuple<string, string, string, bool>[])
        [
            ("r6", "ensures a * c <= b * c", "a = 0, b = 1, c = -1", false),
            ("r7", "ensures result * y == x", "x = 1, y = -2", false),
            ("r6wide", "ensures a * c <= b * c", "a = 0, b = 1, c = -1", true),
            ("r7wide", "ensures result * y == x", "x = 1, y = -2", true),
            ("r16", "ensures result << 4 == x * 16", "x = -576460752303423489", false),
            ("r15fn", "ensures result == a * a + b * b", "a = 1, b = -1", false),
        ])
        {
            PromiseVerdict broken = ProvedKit.Promise(verify, function, promise);
            Check.True(broken.IsBroken, function + " is Broken: " + broken.Reason);
            Check.Equal(inputs, broken.Counterexample!.Shown, function + " inputs closest to 0");
            if (compareFirstReplay)
            {
                PromiseVerdict replayed = ProvedKit.Promise(check, function, promise);
                Check.True(replayed.IsBroken, function + " is Broken without the solver: " + replayed.Reason);
                Check.Equal(inputs, replayed.Counterexample!.Shown, function + " has the same inputs without the solver");
                Check.Equal(broken.Reason, replayed.Reason, function + " keeps the reason from the first replay");
            }
        }

        OverflowVerdict r9 = ProvedKit.Overflows(verify, "r9").Single();
        Check.True(r9.IsBroken, "R9: the product of two limits of 3037000500 overflows: " + r9.Reason);
        Check.Equal("w = 3037000500, h = 3037000500", r9.Counterexample!.Shown, "R9 inputs");
        ProvedKit.EveryProofPassesTheKernel(verify);
        VerificationReport again = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
        Check.Equal(string.Join("\n", verify.Promises.Select(static p => p.Function + " " + p.Proved + " " + p.Reason)), string.Join("\n", again.Promises.Select(static p => p.Function + " " + p.Proved + " " + p.Reason)), "the same verdicts and reasons on a second run");

        using CliKit kit = CliKit.Open("f24-solver-codes");
        await kit.WriteAsync("codes.agni", "lemma motzkin(x: Int, y: Int)\n    ensures x*x*x*x*y*y + x*x*y*y*y*y + 1 >= 3*x*x*y*y\n{ }\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "codes.agni", "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement entry = document.RootElement.GetProperty("promises").EnumerateArray().Single();
        Check.Equal("branch-out-of-steps", entry.GetProperty("reasonCode").GetString(), "verify --json shows the solver reason code");
        Check.Contains(SolverReason.BranchOutOfSteps, entry.GetProperty("reason").GetString()!);
    }

    [Test]
    private static async Task The_solver_budget_holds_every_limit_and_each_reason_is_a_fixed_text_with_a_code(CancellationToken cancellationToken)
    {
        await Task.Yield();
        AlgebraLimits limits = SolverBudget.Default.KernelLimits();
        (string Name, long Actual, long Expected)[] defaults =
        [
            ("degree", limits.MaxDegree, 8),
            ("unknowns", limits.MaxUnknowns, 8),
            ("Gröbner basis", limits.Groebner.MaxBasis, 200),
            ("Gröbner degree", limits.Groebner.MaxDegree, 12),
            ("Gröbner work units", limits.Groebner.MaxSteps, 50_000),
            ("Gröbner number size from the kernel", limits.Groebner.MaxBits, ProofKernel.MaxBits),
            ("Gröbner cofactor degree from the kernel", limits.Groebner.MaxCofactorDegree, ProofKernel.MaxDegree),
            ("Gröbner cofactor terms from the kernel", limits.Groebner.MaxCofactorTerms, ProofKernel.MaxMonomials),
            ("SDP iterations", limits.Sdp.MaxIterations, 120),
            ("SDP side", limits.Sdp.MaxSide, 120),
            ("SDP rounding checks", limits.Sdp.MaxExactChecks, 240),
            ("SDP work", limits.Sdp.MaxWork, 8_000_000),
            ("SDP exact rounding work", limits.Sdp.MaxExactWork, 4_000_000),
            ("SDP retries with a smaller basis", limits.Sdp.SmallerBasisRetries, 3),
            ("LP pivots", limits.Simplex.MaxSteps, 20_000),
            ("LP columns", limits.Simplex.MaxColumns, 2_000),
            ("products", limits.MaxProducts, 2_000),
            ("reduction work", limits.ReductionWork, 50_000),
            ("large-number skip", limits.LargeNumberBits, 62),
            ("written-number digits from the kernel", limits.KernelMaxDigits, ProofKernel.MaxDigits),
            ("goal work", SolverBudget.Default.GoalWork, 2_000_000),
            ("file work", SolverBudget.Default.FileWork, 50_000_000),
        ];
        foreach ((string name, long actual, long expected) in defaults)
        {
            Check.Equal(expected, actual, name);
        }

        Check.Equal(AlgebraLimits.Default, limits, "the default limits come from the solver budget");
        (string Raw, string Code)[] reasons =
        [
            ("the algebra solver ran out of steps (rounding attempts)", "solver-out-of-steps"),
            (GroebnerStop.Steps.Reason(), "solver-out-of-steps"),
            ("the algebra solver ran out of steps (exact rounding work)", "solver-out-of-steps"),
            ("too many unknowns for the algebra solver: 9 (most 8)", "solver-too-many-unknowns"),
            ("too many square terms for the algebra solver: 130 (most 120)", "solver-too-large"),
            ("too many products of facts for the algebra solver: 2100 (most 2000)", "solver-too-large"),
            (GroebnerStop.BasisSize.Reason(), "solver-too-large"),
            (GroebnerStop.NumberSize.Reason(), "solver-proof-too-large"),
            (AlgebraCertificates.TooLargeForKernel, "solver-proof-too-large"),
            (AlgebraCertificates.KernelRefused + ": step 4: the sum does not add up", "solver-kernel-refused"),
            ("the algebra solver's answer did not add up (solver fault)", "solver-fault"),
            ("the numeric search lost precision", "solver-precision"),
            ("the numeric search points to no sum of squares of this shape", "solver-no-proof"),
            (Positivstellensatz.NoCertificate, "solver-no-proof"),
            (SolverReason.FileBudgetUsed, "solver-file-budget"),
        ];
        foreach ((string raw, string code) in reasons)
        {
            string text = SolverReason.Fixed(raw);
            Check.Equal(code, Limits.CodeIn(text), raw + " gives a code; text: " + text);
            Check.True(Limits.SolverCoded.Any(c => c.Code == code && text.StartsWith(c.Text, StringComparison.Ordinal)), raw + " becomes a fixed text: " + text);
        }

        Formula parrilo = Read(Parrilo);
        var spent = new SolverAccount(SolverBudget.Default with { FileWork = 0 });
        ProofAttempt none = AutoProver.Prove(parrilo, [], AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, spent, cancellationToken);
        Check.True(!none.Found, "a used-up file budget stops level 2");
        Check.Equal(SolverReason.FileBudgetUsed, none.SolverReason, "its reason");
        var account = new SolverAccount(SolverBudget.Default);
        int started = 0;
        account.Starting = () => started++;
        ProofAttempt found = AutoProver.Prove(parrilo, [], AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, account, cancellationToken);
        Check.True(found.Found && found.SolverWork > 0 && account.Used == found.SolverWork, "the solver's work is charged to the file budget: " + account.Used);
        Check.True(started > 0, "the progress hook hears that the solver starts");
        long charged = account.Used;
        int searches = started;
        ProofAttempt repeated = AutoProver.Prove(parrilo, [], AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, account, cancellationToken);
        Check.Equal(found.Certificate, repeated.Certificate, "the same solver result is emitted again");
        Check.Equal(charged, account.Used, "reusing an exact branch takes no additional search units");
        Check.Equal(searches, started, "an exact branch is searched once per run");
        var fresh = new SolverAccount(SolverBudget.Default);
        ProofAttempt newRun = AutoProver.Prove(parrilo, [], AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, fresh, cancellationToken);
        Check.True(newRun.Found && fresh.Used > 0, "a new run searches for its own proof");
        Formula motzkin = Read("(<= (* 3 (* x (* x (* y y)))) (+ (+ (* x (* x (* x (* x (* y y))))) (* x (* x (* y (* y (* y y)))))) 1))");
        ProofAttempt open = AutoProver.Prove(motzkin, [], AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, account, cancellationToken);
        Check.True(!open.Found && open.SolverWork > 0, "Motzkin is searched and stays open");
        searches = started;
        ProofAttempt stillOpen = AutoProver.Prove(motzkin, [], AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, account, cancellationToken);
        Check.Equal(open.SolverReason, stillOpen.SolverReason, "the same negative solver result is reused");
        Check.Equal(searches, started, "the negative result takes no additional search");
        Check.True(!AutoProver.Prove(parrilo, []).Found, "without a solver budget level 2 never runs");
    }

    internal static Formula Read(string text)
    {
        int at = 0;
        return ToFormula(Parse(text, ref at));
    }

    private static Node Parse(string text, ref int at)
    {
        while (text[at] == ' ')
        {
            at++;
        }

        if (text[at] != '(')
        {
            int start = at;
            while (at < text.Length && text[at] != ' ' && text[at] != ')')
            {
                at++;
            }

            return new Node(text[start..at], []);
        }

        at++;
        var items = new List<Node>();
        while (true)
        {
            while (text[at] == ' ')
            {
                at++;
            }

            if (text[at] == ')')
            {
                at++;
                return new Node(null, items);
            }

            items.Add(Parse(text, ref at));
        }
    }

    private static Formula ToFormula(Node node)
    {
        if (node.Word is string word)
        {
            return word == "true" ? Formula.True : word == "false" ? Formula.False : Formula.Name(word);
        }

        IReadOnlyList<Node> items = node.Items;
        string head = items[0].Word!;
        return head switch
        {
            "not" => Formula.Not(ToFormula(items[1])),
            "and" => Formula.And(ToFormula(items[1]), ToFormula(items[2])),
            "or" => Formula.Or(ToFormula(items[1]), ToFormula(items[2])),
            "implies" => Formula.Implies(ToFormula(items[1]), ToFormula(items[2])),
            "=" => Formula.Equal(ToTerm(items[1]), ToTerm(items[2])),
            "<=" => Formula.AtMost(ToTerm(items[1]), ToTerm(items[2])),
            "<" => Formula.Below(ToTerm(items[1]), ToTerm(items[2])),
            _ => throw new ArgumentException("unknown formula head " + head, nameof(node)),
        };
    }

    private static ProverTerm ToTerm(Node node)
    {
        if (node.Word is string word)
        {
            return BigInteger.TryParse(word, System.Globalization.CultureInfo.InvariantCulture, out BigInteger value) ? ProverTerm.Number(value) : ProverTerm.Name(word);
        }

        IReadOnlyList<Node> items = node.Items;
        string head = items[0].Word!;
        TermKind? kind = head switch
        {
            "+" => TermKind.Add,
            "-" => TermKind.Subtract,
            "*" => TermKind.Multiply,
            "/" => TermKind.Divide,
            "%" => TermKind.Remainder,
            _ => null,
        };
        return kind is TermKind binary
            ? ProverTerm.Exact(binary, ToTerm(items[1]), ToTerm(items[2]))
            : ProverTerm.Apply(head, [.. items.Skip(1).Select(ToTerm)]);
    }

    private sealed record Node(string? Word, IReadOnlyList<Node> Items);
}
