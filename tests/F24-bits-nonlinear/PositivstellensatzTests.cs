using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Agni.Algebra;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Prover;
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
            ("seven unknowns", ["(< (+ (* a b) (+ (* c d) (+ (* e f) g))) 0)", "(<= 0 (* a b))", "(<= 0 (* c d))", "(<= 0 (* e f))", "(<= 0 g)"], AlgebraLimits.Default, AlgebraMethod.None, "too many unknowns for the algebra solver: 7 (most 6)"),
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

    private const string Samples =
        "lemma chain(x: Int, y: Int, z: Int)\n    requires y == x * x and z == y * y\n    ensures z == x * x * x * x\n{ }\n\n"
        + "lemma parabola(x: Int)\n    ensures x * (10 - x) <= 25\n{ }\n\n"
        + "lemma bowl(a: Int, b: Int)\n    ensures 5*a*a + 2*a*b + 3*b*b - 4*a + 6 > 0\n{ }\n\n"
        + "lemma parrilo(x: Int, y: Int)\n    ensures 2*x*x*x*x + 2*x*x*x*y - x*x*y*y + 5*y*y*y*y >= 0\n{ }\n\n"
        + "lemma cauchy(a: Int, b: Int, c: Int, d: Int)\n    ensures (a*c + b*d) * (a*c + b*d) <= (a*a + b*b) * (c*c + d*d)\n{ }\n\n"
        + "fn mix(p: Int, q: Int) -> Int\n    requires p >= 0 and p <= 1000 and q >= 0 and q <= 1000\n    ensures result >= 0\n{ return p * p - 3 * p * q + 3 * q * q }\n\n"
        + "lemma motzkin(x: Int, y: Int)\n    ensures x*x*x*x*y*y + x*x*y*y*y*y + 1 >= 3*x*x*y*y\n{ }\n\n"
        + "lemma wrong(a: Int, b: Int)\n    ensures (a + b) * (a + b) == a*a + b*b\n{ }\n\n"
        + "fn both(a: Int, b: Int) -> Int\n    requires a >= -1000 and a <= 1000 and b >= -1000 and b <= 1000\n    ensures result == a*a + b*b\n{ return (a + b) * (a + b) }\n\n"
        + "lemma quartics(x: Int, y: Int, z: Int, u: Int, v: Int, w: Int)\n"
        + "    requires -3*x*x*z*z + 2*x*w - 9*y - 15*z - 4 == 0\n"
        + "    requires 6*z*u*u*w + 4*y*y*z + 8*x*x*w + 3*y*z - 7*v*v + 8*u*w + 2*v*w + 1 == 0\n"
        + "    requires -2*x*x*z*w + 5*x*y*u*w + 2*x*y*w*w + 4*x*z*w + 3*u*v*w + 7*z*w*w - 7 == 0\n"
        + "    requires -9*y*y*v*v + x*z*u*w - 4*x*y*v - 4*v*w*w - 9*y*y + 2*x*w - 10 == 0\n"
        + "    requires x*v*v*v + 4*x*u*u*w + 3*x*x*v*w - 6*x + 5*w - 1 == 0\n"
        + "    requires -6*x*z*z*w + y*u*w*w + 5*z*u*w - u*v - 5*w*w - 3 == 0\n"
        + "    requires 7*x*z*v*v + 2*x*y*v + 5*y*v*v - 3*v*v*w + 10*y + 12 == 0\n"
        + "    requires x*z*u*u - z*u*u*v - 7*z*u*v*w + x*w + u*w + u + 14 == 0\n"
        + "    requires -6*x*y*u*v - 6*x*v*v*v + 5*z*u*w - 7*u*v + u*w - 2*v*w + y + 7 == 0\n"
        + "    requires x*x*x*w + 2*y*z*u - 8*z*v*w + 8*z*v - 7*y*w + y - 3 == 0\n"
        + "    ensures x >= 0\n{ }\n";

    [Test]
    private static async Task Verify_proves_the_solver_samples_and_says_why_not_with_a_reason_code_while_build_and_check_skip_level_two(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(Samples, "f24.agni");
        var clock = Stopwatch.StartNew();
        VerificationReport verify = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
        clock.Stop();
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(30), "the samples verify in time, took " + clock.Elapsed.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " ms");
        VerificationReport check = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        VerificationReport build = Verifier.VerifyForBuild(program, cancellationToken);
        (string Function, string Promise)[] proved =
        [
            ("chain", "ensures z == x * x * x * x"),
            ("parabola", "ensures x * (10 - x) <= 25"),
            ("bowl", "ensures 5 * a * a + 2 * a * b + 3 * b * b - 4 * a + 6 > 0"),
            ("parrilo", "ensures 2 * x * x * x * x + 2 * x * x * x * y - x * x * y * y + 5 * y * y * y * y >= 0"),
            ("cauchy", "ensures (a * c + b * d) * (a * c + b * d) <= (a * a + b * b) * (c * c + d * d)"),
            ("mix", "ensures result >= 0"),
        ];
        foreach ((string function, string promise) in proved)
        {
            ProvedKit.IsProved(verify, function, promise);
            Check.True(!ProvedKit.Promise(check, function, promise).Proved, function + ": agni check does not run the algebra solver");
            Check.True(!ProvedKit.Promise(build, function, promise).Proved, function + ": the build does not run the algebra solver");
        }

        (string Function, string Promise, string Code)[] notSure =
        [
            ("motzkin", "ensures x * x * x * x * y * y + x * x * y * y * y * y + 1 >= 3 * x * x * y * y", "solver-no-proof"),
            ("wrong", "ensures (a + b) * (a + b) == a * a + b * b", "solver-no-proof"),
            ("quartics", "ensures x >= 0", "solver-out-of-steps"),
        ];
        foreach ((string function, string promise, string code) in notSure)
        {
            PromiseVerdict verdict = ProvedKit.Promise(verify, function, promise);
            Check.True(!verdict.Proved && !verdict.IsBroken, function + " is not sure: " + verdict.Reason);
            Check.Equal(code, SolverReason.CodeIn(verdict.Reason), function + " reason code; reason: " + verdict.Reason);
        }

        PromiseVerdict both = ProvedKit.Promise(verify, "both", "ensures result == a * a + b * b");
        Check.True(both.IsBroken, "R15 as a function is Broken: " + both.Reason);
        Check.Equal("a = 1, b = -1", both.Counterexample!.Shown, "R15 inputs closest to 0");
        ProvedKit.EveryProofPassesTheKernel(verify);
        VerificationReport again = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
        Check.Equal(string.Join("\n", verify.Promises.Select(static p => p.Function + " " + p.Proved + " " + p.Reason)), string.Join("\n", again.Promises.Select(static p => p.Function + " " + p.Proved + " " + p.Reason)), "the same verdicts and reasons on a second run");

        using CliKit kit = CliKit.Open("f24-solver-codes");
        await kit.WriteAsync("codes.agni", "lemma motzkin(x: Int, y: Int)\n    ensures x*x*x*x*y*y + x*x*y*y*y*y + 1 >= 3*x*x*y*y\n{ }\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "codes.agni", "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        JsonElement entry = document.RootElement.GetProperty("promises").EnumerateArray().Single();
        Check.Equal("solver-no-proof", entry.GetProperty("reasonCode").GetString(), "verify --json shows the solver reason code");
        Check.Contains(SolverReason.NoProof, entry.GetProperty("reason").GetString()!);
    }

    [Test]
    private static async Task The_solver_budget_holds_every_limit_and_each_reason_is_a_fixed_text_with_a_code(CancellationToken cancellationToken)
    {
        await Task.Yield();
        AlgebraLimits limits = SolverBudget.Default.KernelLimits();
        (string Name, long Actual, long Expected)[] defaults =
        [
            ("degree", limits.MaxDegree, 6),
            ("unknowns", limits.MaxUnknowns, 6),
            ("Gröbner basis", limits.Groebner.MaxBasis, 200),
            ("Gröbner degree", limits.Groebner.MaxDegree, 12),
            ("Gröbner work units", limits.Groebner.MaxSteps, 50_000),
            ("Gröbner number size from the kernel", limits.Groebner.MaxBits, ProofKernel.MaxBits),
            ("Gröbner cofactor degree from the kernel", limits.Groebner.MaxCofactorDegree, ProofKernel.MaxDegree),
            ("Gröbner cofactor terms from the kernel", limits.Groebner.MaxCofactorTerms, ProofKernel.MaxMonomials),
            ("SDP iterations", limits.Sdp.MaxIterations, 120),
            ("SDP side", limits.Sdp.MaxSide, 120),
            ("SDP rounding checks", limits.Sdp.MaxExactChecks, 240),
            ("SDP work", limits.Sdp.MaxWork, 20_000_000_000),
            ("LP pivots", limits.Simplex.MaxSteps, 20_000),
            ("LP columns", limits.Simplex.MaxColumns, 2_000),
            ("products", limits.MaxProducts, 2_000),
            ("reduction work", limits.ReductionWork, 50_000),
            ("large-number skip", limits.LargeNumberBits, 62),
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
            ("too many unknowns for the algebra solver: 7 (most 6)", "solver-too-many-unknowns"),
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
            Check.Equal(code, SolverReason.CodeIn(text), raw + " gives a code; text: " + text);
            Check.True(SolverReason.All.Any(c => c.Code == code && text.StartsWith(c.Text, StringComparison.Ordinal)), raw + " becomes a fixed text: " + text);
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
        Check.True(!AutoProver.Prove(parrilo, []).Found, "without a solver budget level 2 never runs");
    }

    private static Formula Read(string text)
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
