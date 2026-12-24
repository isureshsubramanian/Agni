using System.Globalization;
using Agni.Core;

namespace Agni.Obligations;

public enum ProofStepKind
{
    LemmaCall,

    CalcStep,

    Assert,

    Hole,
}

public sealed record ProofStepVerdict(string Function, CoreProof Step, ProofStepKind Kind, int Position, string Text, bool Proved, string Reason)
{
    public Diagnostics.TextSpan Span { get; init; }
}

public static class ProofSteps
{
    public const string HoleLeft = "the proof is not finished: a hole ?? is left here";

    public static CoreProgram View(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return program.Lemmas.Count == 0 ? program : program with { Functions = [.. program.Functions, .. program.Lemmas], Lemmas = [] };
    }

    public static IEnumerable<CoreExpression> Parts(CoreProof proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        foreach (CoreProofGoal goal in proof.Goals)
        {
            yield return goal.Condition;
        }

        if (proof.Conclusion is { } conclusion)
        {
            yield return conclusion;
        }
    }

    internal static (List<ObligationResult> Results, List<ProofStepVerdict> Verdicts) Settle(CoreProgram program, ObligationSet set, IReadOnlyList<ObligationResult> found,
        Func<Obligation, ObligationResult>? unaided = null, CancellationToken cancellationToken = default)
    {
        List<(string Function, CoreProof Step)> owners = Owners(program, cancellationToken);
        var results = new List<ObligationResult>(found);
        if (owners.Count == 0 && !found.Any(static r => r.Obligation.Trusting.Count > 0) && !program.Functions.Any(static f => f.IsLemma))
        {
            return (results, []);
        }

        var judge = new StepJudge(program, set, owners, cancellationToken: cancellationToken);
        for (int i = 0; i < results.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!results[i].Proved && results[i].Obligation.ReliesOn.FirstOrDefault(static s => s.Kind == CoreProofKind.Hole) is { } hole)
            {
                results[i] = results[i] with { Reason = "it relies on " + judge.Describe(hole) + ", so the proof is not finished" };
            }
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            judge.Reset(results);
            for (int i = 0; i < results.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (results[i].Proved && judge.Endless(results[i].Obligation.Function) is { } endless)
                {
                    results[i] = results[i] with { Proved = false, Reason = Limits.LemmaUses + endless + ", which may not finish, so facts about it cannot be trusted", Certificate = null };
                    changed = true;
                }
            }

            for (int i = 0; i < results.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (results[i].Proved && results[i].Obligation.Trusting.Select(c => judge.MeasureTrust(results[i].Obligation.Function, c)).FirstOrDefault(static w => w is not null) is { } doubtful)
                {
                    results[i] = results[i] with { Proved = false, Reason = doubtful, Certificate = null };
                    changed = true;
                }
            }

            for (int i = 0; i < results.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (results[i].Proved && results[i].Obligation.Kind == ObligationKind.Ensures && judge.LemmaBody(results[i].Obligation.Function) is { } weak)
                {
                    results[i] = results[i] with { Proved = false, Reason = weak, Certificate = null };
                    changed = true;
                }
            }

            for (int i = 0; i < results.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ObligationResult result = results[i];
                if (!result.Proved || result.Obligation.ReliesOn.Count == 0)
                {
                    continue;
                }

                var weak = result.Obligation.ReliesOn.Where(s => judge.Status(s) is not null).ToList();
                if (weak.Count == 0)
                {
                    continue;
                }

                if (unaided is not null && Unaided(result, weak, unaided) is { } alone)
                {
                    results[i] = alone with { UnaidedReason = "it relies on " + judge.Describe(judge.Root(weak[0])) + ", which is not proved" };
                    continue;
                }

                results[i] = result with { Proved = false, Reason = "it relies on " + judge.Describe(judge.Root(weak[0])) + ", which is not proved", Certificate = null };
                changed = true;
            }
        }

        judge.Reset(results);
        return (results, judge.Verdicts());
    }

    internal static Func<CoreProof, string?> CheckDependencies(CoreProgram program, ObligationSet set,
        IReadOnlyList<ObligationResult> results, Func<ObligationResult, string?> check)
    {
        program = View(program);
        var judge = new StepJudge(program, set, Owners(program), check);
        judge.Reset(results);
        return judge.CheckStepCertificates;
    }

    private static List<(string Function, CoreProof Step)> Owners(CoreProgram program, CancellationToken cancellationToken = default)
    {
        var owners = new List<(string Function, CoreProof Step)>();
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            owners.AddRange(CoreWalk.Statements(function.Body).OfType<CoreProof>().Select(p => (function.Name, p)));
        }

        foreach (CoreFunction test in program.Tests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            owners.AddRange(CoreWalk.Statements(test.Body).OfType<CoreProof>().Select(p => ("test \"" + test.Name + "\"", p)));
        }

        return owners;
    }

    private static ObligationResult? Unaided(ObligationResult result, List<CoreProof> weak, Func<Obligation, ObligationResult> prove)
    {
        if (result.Obligation.StepFacts.Count == 0 || weak.Any(static s => s.Kind != CoreProofKind.LemmaCall)
            || result.Obligation.ReliesOn.Any(static s => s.Kind == CoreProofKind.Hole))
        {
            return null;
        }

        Obligation alone = result.Obligation.WithoutSteps(weak);
        ObligationResult retried = prove(alone);
        return retried.Proved ? retried with { Obligation = alone } : null;
    }

    private sealed class StepJudge
    {
        private readonly CoreProgram program;

        private readonly ObligationSet set;

        private readonly List<(string Function, CoreProof Step)> owners;

        private readonly ProgramFacts facts;

        private readonly Func<ObligationResult, string?>? check;

        private readonly Dictionary<CoreProof, string> ownerOf = new(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<CoreProof, string?> status = new(ReferenceEqualityComparer.Instance);

        private readonly HashSet<CoreProof> checkingStepCertificates = new(ReferenceEqualityComparer.Instance);

        private readonly Dictionary<string, string?> lemmas = new(StringComparer.Ordinal);

        private readonly Dictionary<string, string?> trusted = new(StringComparer.Ordinal);

        private readonly Dictionary<string, string?> bodies = new(StringComparer.Ordinal);

        private readonly HashSet<string> lemmasInProgress = new(StringComparer.Ordinal);

        private readonly HashSet<string> assumedLemmas = new(StringComparer.Ordinal);

        private readonly List<Action> settled = [];

        private IReadOnlyList<ObligationResult> results = [];

        public StepJudge(CoreProgram program, ObligationSet set, List<(string Function, CoreProof Step)> owners,
            Func<ObligationResult, string?>? check = null, CancellationToken cancellationToken = default)
        {
            this.program = program;
            this.set = set;
            this.owners = owners;
            this.check = check;
            facts = new ProgramFacts(program, cancellationToken);
            foreach ((string function, CoreProof step) in owners)
            {
                ownerOf[step] = function;
            }
        }

        public void Reset(IReadOnlyList<ObligationResult> now)
        {
            results = now;
            status.Clear();
            lemmas.Clear();
            trusted.Clear();
            bodies.Clear();
            lemmasInProgress.Clear();
            assumedLemmas.Clear();
            settled.Clear();
        }

        public string? Endless(string function) =>
            facts.Find(function) is { IsLemma: true } && facts.MayNotFinish(function, Finishes) is { } endless ? facts.DescribeCall(function, endless) : null;

        public string Describe(CoreProof step)
        {
            string where = Verifier.Where(program, step.Span);
            return step.Kind switch
            {
                CoreProofKind.Hole => "the proof hole ?? on " + where,
                CoreProofKind.Calc => "the calc chain on " + where,
                CoreProofKind.Assert => "'" + step.Text + "' on " + where,
                _ => "the lemma call " + step.Text + " on " + where,
            };
        }

        public CoreProof Root(CoreProof step)
        {
            var seen = new HashSet<CoreProof>(ReferenceEqualityComparer.Instance) { step };
            CoreProof root = step;
            while (Own(root).Where(static r => !r.Proved).SelectMany(static r => r.Obligation.ReliesOn)
                .FirstOrDefault(s => !seen.Contains(s) && Status(s) is not null) is { } deeper)
            {
                seen.Add(deeper);
                root = deeper;
            }

            return root;
        }

        public string? Status(CoreProof step)
        {
            if (status.TryGetValue(step, out string? known))
            {
                return known;
            }

            status[step] = "it depends on itself";
            string? why = Compute(step);
            status[step] = why;
            settled.Add(() => status.Remove(step));
            return why;
        }

        public string? CheckStepCertificates(CoreProof step)
        {
            if (!checkingStepCertificates.Add(step))
            {
                return null;
            }

            try
            {
                return Status(step);
            }
            finally
            {
                checkingStepCertificates.Remove(step);
            }
        }

        private string? Compute(CoreProof step)
        {
            if (step.Kind == CoreProofKind.Hole)
            {
                return HoleLeft;
            }

            string owner = ownerOf.GetValueOrDefault(step) ?? string.Empty;
            if (Crowded(owner) is { } crowded)
            {
                return crowded;
            }

            foreach (ObligationResult result in Own(step).OrderBy(static r => r.Obligation.Limitation?.StartsWith(Limits.RangeInProof, StringComparison.Ordinal) == true))
            {
                if (Failure(result) is { } failure)
                {
                    return result.Obligation.Kind == ObligationKind.Requires
                        ? "its 'requires' is not shown at this call: " + failure
                        : failure;
                }
            }

            if (Distrusted(owner, step) is { } distrusted)
            {
                return distrusted;
            }

            if (step.Kind == CoreProofKind.LemmaCall && step.Lemma is { } lemma && !string.Equals(lemma, owner, StringComparison.Ordinal))
            {
                if (Lemma(lemma, owner) is { } weak)
                {
                    return "the lemma " + lemma + " is not proved itself: " + weak;
                }
            }

            foreach (CoreCall call in Calls(step))
            {
                if (facts.Find(call.Function) is { IsLemma: false } callee && !CoreWalk.IsPromiseHelper(callee.Name) && !CoreDataNames.IsHelper(callee.Name)
                    && (!Finishes(callee) || facts.MayNotFinish(callee.Name, Finishes) is not null))
                {
                    return "it uses " + facts.DescribeCall(owner, callee.Name) + ", which may not finish";
                }
            }

            return null;
        }

        private string? Crowded(string owner)
        {
            FunctionSummary? summary = set.Functions.Concat(set.Tests).FirstOrDefault(f => string.Equals(f.Name, owner, StringComparison.Ordinal)
                || string.Equals("test \"" + f.Name + "\"", owner, StringComparison.Ordinal));
            return summary?.TooComplex;
        }

        private IEnumerable<ObligationResult> Own(CoreProof step) =>
            results.Where(r => ReferenceEquals(r.Obligation.Proof, step));

        private string? Failure(ObligationResult result)
        {
            if (!result.Proved)
            {
                return result.Reason;
            }

            if (check is null)
            {
                return null;
            }

            if (check(result) is { } failure)
            {
                return failure;
            }

            foreach (CoreProof step in result.Obligation.ReliesOn)
            {
                if (CheckStepCertificates(step) is { } weak)
                {
                    return weak;
                }
            }

            return null;
        }

        private static IEnumerable<CoreCall> Calls(CoreProof step) =>
            CoreWalk.Expressions(step.Steps).Concat(Parts(step).SelectMany(CoreWalk.Within)).OfType<CoreCall>();

        private string? Lemma(string name, string owner)
        {
            if (lemmas.TryGetValue(name, out string? known))
            {
                if (lemmasInProgress.Contains(name) && Inductive(name, owner))
                {
                    assumedLemmas.Add(name);
                    return null;
                }

                return known;
            }

            int mark = settled.Count;
            lemmasInProgress.Add(name);
            lemmas[name] = "it depends on itself through other lemmas";
            string? why = ComputeLemma(name);
            lemmasInProgress.Remove(name);
            if (assumedLemmas.Remove(name) && why is not null)
            {
                for (int i = settled.Count - 1; i >= mark; i--)
                {
                    settled[i]();
                }

                settled.RemoveRange(mark, settled.Count - mark);
            }

            lemmas[name] = why;
            settled.Add(() => lemmas.Remove(name));
            return why;
        }

        private bool Inductive(string name, string owner)
        {
            if (check is null || facts.Find(owner) is not { IsLemma: true } || !facts.InCircle(owner, name))
            {
                return false;
            }

            foreach (string member in facts.Circle(name).Append(name))
            {
                if (facts.Find(member) is not { IsLemma: true, Decreases: not null } lemma || Termination.Open(lemma, facts) is not null)
                {
                    return false;
                }

                var shrinks = results.Where(r => Termination.IsTermination(r.Obligation.Kind) && string.Equals(r.Obligation.Function, member, StringComparison.Ordinal)).ToList();
                if (shrinks.Count == 0 || shrinks.Any(r => Failure(r) is not null))
                {
                    return false;
                }
            }

            return true;
        }

        private string? ComputeLemma(string name)
        {
            if (facts.Find(name) is not { } lemma)
            {
                return "it was not found";
            }

            if (Crowded(name) is { } crowded)
            {
                return crowded;
            }

            if (Termination.Open(lemma, facts) is { } open)
            {
                return open;
            }

            if (LoopVerdicts.Unfinished(program, name, results) is { } unfinished)
            {
                return unfinished.Reason;
            }

            if (LemmaBody(name) is { } body)
            {
                return body;
            }

            foreach (ObligationResult result in results.Where(r => r.Obligation.Kind == ObligationKind.Ensures && string.Equals(r.Obligation.Function, name, StringComparison.Ordinal)))
            {
                if (Failure(result) is { } failure)
                {
                    return failure;
                }
            }

            return facts.MayNotFinish(name, Finishes) is { } endless ? Limits.CalleeMayNotFinish + " (" + facts.DescribeCall(name, endless) + ")" : null;
        }

        public string? LemmaBody(string name)
        {
            if (facts.Find(name) is not { IsLemma: true })
            {
                return null;
            }

            if (bodies.TryGetValue(name, out string? known))
            {
                return known;
            }

            bodies[name] = "it depends on itself through the promises it uses";
            string? why = ComputeLemmaBody(name);
            bodies[name] = why;
            settled.Add(() => bodies.Remove(name));
            return why;
        }

        private string? ComputeLemmaBody(string name)
        {
            foreach (ObligationResult result in results.Where(r => r.Obligation.Kind == ObligationKind.Requires && r.Obligation.Proof is null
                && string.Equals(r.Obligation.Function, name, StringComparison.Ordinal)))
            {
                if (Failure(result) is { } failure)
                {
                    return "its 'requires' is not shown at a call in the lemma: " + failure;
                }
            }

            foreach (ObligationResult result in results.Where(r => r.Obligation.Kind == ObligationKind.ProofStep && r.Obligation.Proof is null
                && string.Equals(r.Obligation.Function, name, StringComparison.Ordinal)))
            {
                if (Failure(result) is { } failure)
                {
                    return failure;
                }
            }

            return Distrusted(name, null);
        }

        private string? Distrusted(string owner, CoreProof? step)
        {
            foreach (ProofTrust trust in set.Trusts.Where(t => string.Equals(t.Function, owner, StringComparison.Ordinal) && ReferenceEquals(t.Step, step)))
            {
                if (Trusted(trust.Callee) is { } why)
                {
                    return "it uses what " + program.ShownName(trust.Callee) + " promises, and proof code trusts a promise only when it is Proved: " + why;
                }
            }

            return null;
        }

        public string? MeasureTrust(string owner, string callee)
        {
            string? why = facts.Needs(callee, owner) ? "it depends on " + program.ShownName(owner) + " itself, which goes round in a circle" : Trusted(callee);
            return why is null ? null
                : "it uses what " + program.ShownName(callee) + " promises, and a 'decreases' line never runs, so it trusts a promise only when it is Proved: " + why;
        }

        private string? Trusted(string name)
        {
            if (trusted.TryGetValue(name, out string? known))
            {
                return known;
            }

            trusted[name] = "its promises are proved only by proof code that uses them, which goes round in a circle";
            string? why = ComputeTrusted(name);
            trusted[name] = why;
            settled.Add(() => trusted.Remove(name));
            return why;
        }

        private string? ComputeTrusted(string name)
        {
            if (OwnTrust(name) is { } own)
            {
                return own;
            }

            foreach (string inner in Reached(name))
            {
                if (OwnTrust(inner) is { } why)
                {
                    return "it calls " + program.ShownName(inner) + ", and proof code trusts a function only when the functions it calls are trusted too: " + why;
                }
            }

            return null;
        }

        private List<string> Reached(string name)
        {
            var reached = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal) { name };
            var work = new Stack<string>();
            work.Push(name);
            while (work.Count > 0)
            {
                if (facts.Find(work.Pop()) is not { } function)
                {
                    continue;
                }

                IEnumerable<string> called = CoreWalk.Expressions(function.Body).SelectMany(e => CoreWalk.Callees(program, e))
                    .Concat(function.Promises.Concat(function.InheritedPromises).Select(static p => p.Helper));
                foreach (string next in called)
                {
                    if (!seen.Add(next) || facts.Find(next) is not { IsLemma: false } found)
                    {
                        continue;
                    }

                    work.Push(next);
                    if (!CoreWalk.IsPromiseHelper(found.Name) && !CoreDataNames.IsHelper(found.Name))
                    {
                        reached.Add(found.Name);
                    }
                }
            }

            return reached;
        }

        private string? OwnTrust(string name)
        {
            if (facts.Find(name) is not { } callee)
            {
                return "it was not found";
            }

            if (Crowded(name) is { } crowded)
            {
                return crowded;
            }

            if (!Finishes(callee) || facts.MayNotFinish(name, Finishes) is not null)
            {
                return "it may not finish";
            }

            foreach (CoreCheck check in CoreWalk.Statements(callee.Body).OfType<CoreCheck>()
                .Where(static c => c.Kind is CoreCheckKind.Assert or CoreCheckKind.Present or CoreCheckKind.RangeRule or CoreCheckKind.Failed))
            {
                var own = results.Where(r => r.Obligation.Kind == ObligationKind.InnerCheck && ReferenceEquals(r.Obligation.Check, check)
                    && string.Equals(r.Obligation.Function, name, StringComparison.Ordinal)).ToList();
                if (own.Count == 0)
                {
                    return "a check inside it is only made as the program runs (" + Verifier.Where(program, check.Span) + ")";
                }

                if (own.FirstOrDefault(static r => !r.Proved) is { } open)
                {
                    return "a check inside it on " + Verifier.Where(program, check.Span) + " is not proved, so it is only made as the program runs: " + open.Reason;
                }
            }

            foreach (ObligationResult result in results.Where(r => string.Equals(r.Obligation.Function, name, StringComparison.Ordinal)
                && r.Obligation.Kind is not (ObligationKind.Twin or ObligationKind.TwinLemma)))
            {
                if (Failure(result) is { } failure)
                {
                    string where = Verifier.Where(program, result.Obligation.Span);
                    return result.Obligation.Kind == ObligationKind.Ensures
                        ? (result.Counterexample is not null ? "its 'ensures' is broken (at the return on " + where + ")" : "its 'ensures' is not proved at the return on " + where + ": " + failure)
                        : "a check inside it on " + where + " is not proved: " + failure;
                }

                foreach (CoreProof step in result.Obligation.ReliesOn)
                {
                    if (Status(step) is { } weak)
                    {
                        return "it relies on " + Describe(step) + ", which is not proved: " + weak;
                    }
                }
            }

            foreach ((string function, CoreProof step) in owners.Where(o => string.Equals(o.Function, name, StringComparison.Ordinal)))
            {
                if (Status(step) is { } weak)
                {
                    return "it relies on " + Describe(step) + ", which is not proved: " + weak;
                }
            }

            return null;
        }

        private bool Finishes(CoreFunction callee)
        {
            if (callee.Library is { } imported)
            {
                return imported.ProvedEnsures.Count > 0;
            }

            if (Termination.Open(callee, facts) is not null)
            {
                return false;
            }

            if (set.Functions.FirstOrDefault(f => string.Equals(f.Name, callee.Name, StringComparison.Ordinal)) is { } summary)
            {
                return summary.TooComplex is null && LoopVerdicts.Unfinished(program, callee.Name, results) is null;
            }

            return !CoreWalk.Statements(callee.Body).Any(static s => s is CoreLoop { Quantifier: null })
                && (!facts.CallsItself(callee.Name) || (facts.TaskOwner(callee.Name) is { } owner && Finishes(owner)));
        }

        public List<ProofStepVerdict> Verdicts()
        {
            var verdicts = new List<ProofStepVerdict>();
            foreach ((string function, CoreProof step) in owners)
            {
                switch (step.Kind)
                {
                    case CoreProofKind.Calc:
                    {
                        string? shared = Shared(step, function);
                        for (int i = 0; i < step.Goals.Count; i++)
                        {
                            CoreProofGoal goal = step.Goals[i];
                            ObligationResult? failed = Own(step).FirstOrDefault(r => r.Obligation.Span == goal.Span && !r.Proved);
                            string? why = failed?.Reason ?? shared;
                            verdicts.Add(new ProofStepVerdict(function, step, ProofStepKind.CalcStep, i + 1, "calc on " + Verifier.Where(program, step.Span) + ", step " + (i + 1).ToString(CultureInfo.InvariantCulture) + ": " + goal.Text, why is null, why ?? Verifier.ProvedReason) { Span = goal.Span });
                        }

                        break;
                    }

                    default:
                    {
                        string? why = Status(step);
                        ProofStepKind kind = step.Kind switch
                        {
                            CoreProofKind.Hole => ProofStepKind.Hole,
                            CoreProofKind.Assert => ProofStepKind.Assert,
                            _ => ProofStepKind.LemmaCall,
                        };
                        string text = step.Kind switch
                        {
                            CoreProofKind.Hole => "hole ?? at " + Verifier.Where(program, step.Span),
                            CoreProofKind.LemmaCall => "lemma call " + step.Text,
                            _ => step.Text,
                        };
                        verdicts.Add(new ProofStepVerdict(function, step, kind, 0, text, why is null, why ?? Verifier.ProvedReason) { Span = step.Span });
                        break;
                    }
                }
            }

            return verdicts;
        }

        private string? Shared(CoreProof step, string owner)
        {
            if (Crowded(owner) is { } crowded)
            {
                return crowded;
            }

            foreach (CoreCall call in Calls(step))
            {
                if (facts.Find(call.Function) is { IsLemma: false } callee && !CoreWalk.IsPromiseHelper(callee.Name) && !CoreDataNames.IsHelper(callee.Name)
                    && (!Finishes(callee) || facts.MayNotFinish(callee.Name, Finishes) is not null))
                {
                    return "it uses " + facts.DescribeCall(owner, callee.Name) + ", which may not finish";
                }
            }

            if (Distrusted(owner, step) is { } distrusted)
            {
                return distrusted;
            }

            return Own(step).FirstOrDefault(r => !r.Proved
                && (r.Obligation.Kind != ObligationKind.ProofStep || !step.Goals.Any(g => g.Span == r.Obligation.Span))) is { } other ? other.Reason : null;
        }
    }
}
