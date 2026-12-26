using System.Globalization;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Obligations;
using Agni.Prover;

namespace Agni.Fallbacks;

public sealed record SeedVerdict(int Seed, string Verdict, string Reason);

public sealed record StabilityItem(
    string RawFunction,
    string Function,
    bool IsPromise,
    string Kind,
    string Text,
    TextSpan Span,
    int Line,
    int Column,
    IReadOnlyList<SeedVerdict> Verdicts)
{
    public bool IsFragile => Verdicts.Select(static v => v.Verdict).Distinct(StringComparer.Ordinal).Skip(1).Any();

    public int ProvedOrders => Verdicts.Count(static v => string.Equals(v.Verdict, StabilityVerifier.ProvedWord, StringComparison.Ordinal));
}

public sealed record StabilityReport(
    IReadOnlyList<int> Seeds,
    IReadOnlyList<StabilityItem> Items,
    IReadOnlyList<StabilityItem> Fragile,
    int PromiseCount,
    int FragilePromiseCount,
    int CheckCount,
    int FragileCheckCount)
{
    public bool IsStable => Fragile.Count == 0;
}

public static class StabilityVerifier
{
    public const string ProvedWord = "Proved";

    public const string BrokenWord = "Broken";

    public const string NotSureWord = "not sure";

    public const string NoCallerWord = "no caller yet";

    public const string BoundedWord = "Bounded";

    public static Task<StabilityReport> CheckAsync(CoreProgram program, CancellationToken cancellationToken) =>
        CheckAsync(program, ProofOrder.ExtraSeeds, cancellationToken);

    public static async Task<StabilityReport> CheckAsync(
        CoreProgram program, IReadOnlyList<int> extraSeeds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(extraSeeds);
        var seeds = new List<int>(1 + extraSeeds.Count) { 0 };
        foreach (int seed in extraSeeds)
        {
            seeds.Add(seed);
        }

        var runs = new List<(int Seed, VerificationReport Report)>(seeds.Count);
        foreach (int seed in seeds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VerificationReport report = await Counterexamples
                .VerifyAsync(program, new VerifyOptions { OrderSeed = seed }, runMain: true, new ReplayRuns(), null, SolverBudget.Default, cancellationToken)
                .ConfigureAwait(false);
            runs.Add((seed, report));
        }

        return Compare(program, runs);
    }

    public static StabilityReport Compare(
        CoreProgram program, IReadOnlyList<(int Seed, VerificationReport Report)> runs)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(runs);
        var keys = new List<ItemKey>();
        var seen = new HashSet<ItemKey>();
        var descriptors = new Dictionary<ItemKey, ItemDescriptor>();
        var perRun = new List<(int Seed, Dictionary<ItemKey, (string Verdict, string Reason)> Map)>(runs.Count);

        var variants = program.Functions.Where(static f => f.SpecializedFrom is not null)
            .ToDictionary(static f => f.Name, static f => f.SpecializedFrom!, StringComparer.Ordinal);
        foreach ((int seed, VerificationReport report) in runs)
        {
            var map = new Dictionary<ItemKey, (string Verdict, string Reason)>();
            foreach ((ItemKey key, ItemDescriptor descriptor, string verdict, string reason) in Collect(program, WrittenVerdicts.ForReport(program, report)))
            {
                ItemKey written = key;
                if (variants.TryGetValue(key.Function, out string? original))
                {
                    string identity = key.Identity.StartsWith(key.Function + "$", StringComparison.Ordinal)
                        ? original + key.Identity[key.Function.Length..]
                        : key.Identity;
                    written = key with { Function = original, Identity = identity };
                }

                if (seen.Add(written))
                {
                    keys.Add(written);
                    descriptors.Add(written, descriptor with { RawFunction = written.Function });
                }

                map[written] = (verdict, reason);
            }

            perRun.Add((seed, map));
        }

        var items = new List<StabilityItem>(keys.Count);
        foreach (ItemKey key in keys)
        {
            ItemDescriptor descriptor = descriptors[key];
            LinePosition position = program.PositionAt(descriptor.Span.Start, descriptor.Span);
            var verdicts = new List<SeedVerdict>(perRun.Count);
            foreach ((int seed, Dictionary<ItemKey, (string Verdict, string Reason)> map) in perRun)
            {
                (string verdict, string reason) = map.TryGetValue(key, out (string Verdict, string Reason) found)
                    ? found
                    : ("not checked", "not reached in this order");
                verdicts.Add(new SeedVerdict(seed, verdict, reason));
            }

            items.Add(new StabilityItem(
                descriptor.RawFunction,
                descriptor.Function,
                descriptor.IsPromise,
                descriptor.Kind,
                descriptor.Text,
                descriptor.Span,
                position.Line,
                position.Column,
                verdicts));
        }

        List<StabilityItem> fragile = [.. items.Where(static item => item.IsFragile)];
        int promiseCount = items.Count(static item => item.IsPromise);
        int fragilePromiseCount = fragile.Count(static item => item.IsPromise);
        int checkCount = items.Count - promiseCount;
        int fragileCheckCount = fragile.Count - fragilePromiseCount;
        return new StabilityReport(
            [.. runs.Select(static r => r.Seed)],
            items,
            fragile,
            promiseCount,
            fragilePromiseCount,
            checkCount,
            fragileCheckCount);
    }

    private readonly record struct ItemKey(string Group, string Function, string Identity, int Start, int Length, int Extra);

    private sealed record ItemDescriptor(string RawFunction, string Function, bool IsPromise, string Kind, string Text, TextSpan Span);

    private static IEnumerable<(ItemKey Key, ItemDescriptor Descriptor, string Verdict, string Reason)> Collect(
        CoreProgram program, VerificationReport report)
    {
        foreach (PromiseVerdict promise in report.Promises)
        {
            string kind = promise.Promise.Kind == CorePromiseKind.Requires ? "requires" : "ensures";
            var key = new ItemKey("promise", promise.Function, promise.Promise.Helper, promise.Promise.Span.Start, promise.Promise.Span.Length, 0);
            var descriptor = new ItemDescriptor(promise.Function, program.ShownName(promise.Function), true, kind, promise.Promise.Text, promise.Promise.Span);
            string verdict = promise.NoCaller ? NoCallerWord : Word(promise.Proved, promise.Counterexample, promise.IsBounded ? promise.Bound : null);
            yield return (key, descriptor, verdict, promise.Reason);
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            string kind = loop.Promise.IsInvariant ? "invariant" : "decreases";
            var key = new ItemKey("loop", loop.Function, loop.Promise.Helper, loop.Promise.Span.Start, loop.Promise.Span.Length, 0);
            var descriptor = new ItemDescriptor(loop.Function, program.ShownName(loop.Function), true, kind, loop.Promise.Text, loop.Promise.Span);
            yield return (key, descriptor, Word(loop.Proved, loop.Counterexample, null), loop.Reason);
        }

        foreach (AssertVerdict assert in report.InnerChecks)
        {
            string kind = assert.Check.IsRangeFit ? "range fit" : assert.Check.IsUnwrap ? "unwrap" : assert.Check.IsExitCode ? "exit code" : "assert";
            string check = assert.Check.IsRangeFit ? "value fits " + assert.Check.Promiser + " where " + assert.Check.Description : (assert.Check.IsUnwrap || assert.Check.IsExitCode ? string.Empty : "assert ") + assert.Check.Description;
            string text = check + " at " + Verifier.Where(program, assert.Check.Span);
            var key = new ItemKey(kind, assert.Function, check, assert.Check.Span.Start, assert.Check.Span.Length, 0);
            var descriptor = new ItemDescriptor(assert.Function, program.ShownName(assert.Function), false, kind, text, assert.Check.Span);
            yield return (key, descriptor, Word(assert.Proved, assert.Counterexample, assert.IsBounded ? assert.Bound : null), assert.Reason);
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            string symbol = overflow.Operation.Operation switch
            {
                CoreOperation.RoundToInt => ".round()",
                CoreOperation.TextPart => "[..]",
                CoreOperation.TextAt => "[]",
                _ => CoreOperations.Symbol(overflow.Operation.Operation),
            };
            string text = OverflowText(program, overflow, symbol);
            var key = new ItemKey("arithmetic", overflow.Function, symbol, overflow.Operation.Span.Start, overflow.Operation.Span.Length, (int)overflow.Operation.Operation);
            var descriptor = new ItemDescriptor(overflow.Function, program.ShownName(overflow.Function), false, "arithmetic", text, overflow.Operation.Span);
            yield return (key, descriptor, Word(overflow.Proved, overflow.Counterexample, overflow.IsBounded ? overflow.Bound : null), overflow.Reason);
        }

        foreach (ProofStepVerdict step in report.ProofSteps)
        {
            string kind = step.Kind switch
            {
                ProofStepKind.CalcStep => "calc-step",
                ProofStepKind.Assert => "proof-assert",
                ProofStepKind.Hole => "hole",
                _ => "lemma-call",
            };
            var key = new ItemKey("proof-step", step.Function, step.Text, step.Span.Start, step.Span.Length, step.Position);
            var descriptor = new ItemDescriptor(step.Function, program.ShownName(step.Function), false, kind, step.Text, step.Span);
            yield return (key, descriptor, step.Proved ? ProvedWord : NotSureWord, step.Reason);
        }
    }

    private static string Word(bool proved, Counterexample? broken, int? bound) =>
        broken is not null ? BrokenWord
        : proved ? ProvedWord
        : bound is { } n ? BoundedWord + " " + n.ToString(CultureInfo.InvariantCulture)
        : NotSureWord;

    private static string OverflowText(CoreProgram program, OverflowVerdict overflow, string symbol) =>
        "'" + symbol + "' at " + Verifier.Where(program, overflow.Operation.Span) + (overflow.Operation.Operation switch
        {
            CoreOperation.DivideInt => " cannot overflow or divide by zero",
            CoreOperation.RemainderInt => " cannot divide by zero",
            CoreOperation.RoundToInt => " must produce a value that fits in Int",
            CoreOperation.ShiftLeft or CoreOperation.ShiftRight => " has a count from 0 to 63",
            CoreOperation.TextPart or CoreOperation.TextAt => " stays inside the text",
            CoreOperation.TextSplit or CoreOperation.TextReplace => " never looks for an empty text",
            _ => " cannot overflow",
        });
}
