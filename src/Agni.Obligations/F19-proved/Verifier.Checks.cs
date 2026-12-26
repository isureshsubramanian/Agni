using Agni.Core;

namespace Agni.Obligations;

public static partial class Verifier
{
    private enum CheckGroup
    {
        Asserts,
        RangeFits,
        Unwraps,
    }

    public static IEnumerable<CoreCheck> AssertsOf(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.Kind != CoreFunctionKind.Function || function.IsLemma
            ? []
            : RuntimeChecks(function.Body).Where(static check => check.Kind == CoreCheckKind.Assert);
    }

    public static IEnumerable<CoreCheck> UnwrapsOf(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.Kind != CoreFunctionKind.Function || function.IsLemma
            ? []
            : RuntimeChecks(function.Body).Where(static check => check.IsUnwrap);
    }

    private static List<DotNetCallVerdict> DotNetCalls(CoreProgram program, IEnumerable<FunctionSummary> functions, IReadOnlyList<ObligationResult> results, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        var verdicts = new List<DotNetCallVerdict>();
        var summaries = functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        var numbers = results.Where(static r => r.Obligation.DotNetCall is not null)
            .ToLookup<ObligationResult, CoreForeignCall>(static r => r.Obligation.DotNetCall!, ReferenceEqualityComparer.Instance);
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (function.Kind != CoreFunctionKind.Function || function.IsLemma || IsPackageCode(program, function) || InTest(program, function))
            {
                continue;
            }

            string owner = summaries.ContainsKey(function.Name) ? function.Name : tasks.OwnerOf(function.Name) ?? function.Name;
            if (!summaries.ContainsKey(owner) || !IsNamedOrLifted(owner, only))
            {
                continue;
            }

            foreach (CoreForeignCall call in CoreWalk.Expressions(function.Body).OfType<CoreForeignCall>().Distinct<CoreForeignCall>(ReferenceEqualityComparer.Instance))
            {
                if (!call.Target.CatchesFailure)
                {
                    verdicts.Add(new DotNetCallVerdict(owner, call, Limits.DotNetMayFail));
                }
                else if (Enumerable.Range(0, call.Arguments.Count).Any(i => call.Target.LimitsOf(i) is not null)
                    && (!numbers[call].Any() || numbers[call].Any(static r => !r.Proved)))
                {
                    verdicts.Add(new DotNetCallVerdict(owner, call, Limits.DotNetNumber));
                }
            }
        }

        return verdicts;
    }

    private static void AddUnfollowed(
        CoreProgram program, IEnumerable<FunctionSummary> functions, List<OverflowVerdict> verdicts, Func<CorePrimitive, bool> known, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        var summaries = functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        if (summaries.Values.All(static f => f.TooComplex is null))
        {
            return;
        }

        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (function.Kind != CoreFunctionKind.Function || function.IsLemma || IsPackageCode(program, function))
            {
                continue;
            }

            string owner = summaries.ContainsKey(function.Name) ? function.Name : tasks.OwnerOf(function.Name) ?? function.Name;
            if (!summaries.TryGetValue(owner, out FunctionSummary? summary) || summary.TooComplex is not { } crowded || !IsNamedOrLifted(owner, only))
            {
                continue;
            }

            var neverRun = new HashSet<CoreExpression>(
                CoreWalk.Statements(function.Body).OfType<CoreProof>().SelectMany(static p => CoreWalk.Expressions([p])), ReferenceEqualityComparer.Instance);
            foreach (CorePrimitive operation in CoreWalk.Expressions(function.Body).OfType<CorePrimitive>().Distinct<CorePrimitive>(ReferenceEqualityComparer.Instance))
            {
                if (operation is { Span.Length: > 0, IsLoopIncrement: false } && MayStop(operation) && !neverRun.Contains(operation) && !known(operation))
                {
                    verdicts.Add(new OverflowVerdict(owner, operation, false, crowded));
                }
            }
        }
    }

    private static bool MayStop(CorePrimitive primitive) => primitive.Operation switch
    {
        CoreOperation.ListSlice or CoreOperation.ListGet or CoreOperation.ListSet => primitive.Written,
        CoreOperation.DivideInt => primitive.Arguments is not [_, CoreConstant { Value: long and not (0 or -1) }],
        CoreOperation.RemainderInt => primitive.Arguments is not [_, CoreConstant { Value: long and not 0 }],
        CoreOperation.ShiftLeft or CoreOperation.ShiftRight => primitive.Arguments is not [_, CoreConstant { Value: long and >= 0 and <= 63 }],
        CoreOperation.TextSplit or CoreOperation.TextReplace => primitive.Arguments is not [_, CoreConstant { Value: string { Length: > 0 } }, ..],
        _ => IsCheckedArithmetic(primitive.Operation),
    };

    private static bool IsCheckedArithmetic(CoreOperation operation) => operation is CoreOperation.AddInt or CoreOperation.SubtractInt or CoreOperation.MultiplyInt
        or CoreOperation.NegateInt
        or CoreOperation.RoundToInt or CoreOperation.TextPart or CoreOperation.TextAt;

    private static IEnumerable<CoreCheck> RuntimeChecks(IEnumerable<CoreStatement> statements)
    {
        foreach (CoreStatement statement in statements)
        {
            IEnumerable<CoreCheck> inner = statement switch
            {
                CoreCheck check => [check],
                CoreIf choice => RuntimeChecks(choice.Then.Concat(choice.Else)),
                CoreSequenceLoop loop => RuntimeChecks(loop.Before.Concat(loop.Body)),
                CoreLoop loop => RuntimeChecks(loop.Before.Concat(loop.Body).Concat(loop.Next)),
                _ => [],
            };
            foreach (CoreCheck check in inner)
            {
                yield return check;
            }
        }
    }

    private static IEnumerable<FunctionSummary> TestCheckSummaries(IEnumerable<FunctionSummary> tests) =>
        tests.Select(static test => test with { Name = LoopVerdicts.TestCaller(test.Name) });

    private static List<AssertVerdict> Checks(CoreProgram program, IEnumerable<FunctionSummary> functions, IReadOnlyList<ObligationResult> results, IReadOnlyList<LoopVerdict> loops, IReadOnlySet<string>? only, CheckGroup group, CancellationToken cancellationToken)
    {
        bool rangeFits = group == CheckGroup.RangeFits;
        bool shared = group != CheckGroup.Asserts;
        var verdicts = new List<AssertVerdict>();
        var summaries = functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        foreach (CoreFunction function in rangeFits ? program.Functions.Concat(program.Tests) : program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (shared && (IsPackageCode(program, function) || (group == CheckGroup.Unwraps && InTest(program, function))))
            {
                continue;
            }

            string owner = function.Kind == CoreFunctionKind.Test ? LoopVerdicts.TestCaller(function.Name) : function.Name;
            if (shared && !summaries.ContainsKey(owner))
            {
                owner = tasks.OwnerOf(owner) ?? owner;
            }

            if (!summaries.TryGetValue(owner, out FunctionSummary? summary) || !IsNamedOrLifted(owner, only))
            {
                continue;
            }

            IEnumerable<CoreCheck> checks = group switch
            {
                CheckGroup.RangeFits => RangeFitsOf(function),
                CheckGroup.Unwraps => UnwrapsOf(function),
                _ => AssertsOf(function),
            };
            foreach (CoreCheck check in checks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                verdicts.Add(JudgeCheck(program, owner, check, summary, results, loops));
            }
        }

        if (rangeFits)
        {
            var observed = results.Where(static r => r.Obligation is { Kind: ObligationKind.InnerCheck, Check.IsRangeFit: true })
                .ToLookup<ObligationResult, CoreCheck>(static r => r.Obligation.Check!, ReferenceEqualityComparer.Instance);
            foreach (CoreFunction helper in program.Functions.Where(static f => f.IsPromise || CoreWalk.IsPromiseHelper(f.Name)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsPackageCode(program, helper) || summaries.ContainsKey(helper.Name))
                {
                    continue;
                }

                string host = HostOf(helper)?.Name ?? helper.Name;
                foreach (CoreCheck check in RangeFitsOf(helper))
                {
                    string[] owners = [.. observed[check].Select(static r => r.Obligation.Function).Distinct(StringComparer.Ordinal)];
                    foreach (string caller in owners.Where(c => IsNamedOrLifted(c, only) && summaries.ContainsKey(c)))
                    {
                        verdicts.Add(JudgeCheck(program, caller, check, summaries[caller], results, loops));
                    }

                    if (owners.Length == 0 && IsNamedOrLifted(host, only))
                    {
                        verdicts.Add(new AssertVerdict(host, check, false, Limits.UncheckedPromiseRangeFit));
                    }
                }
            }
        }

        return group != CheckGroup.Unwraps ? verdicts
            : [.. verdicts.GroupBy(static v => (v.Function, v.Check.Span, v.Check.Description, v.Check.Kind))
                .Select(static g => g.FirstOrDefault(static v => v.IsBroken) ?? g.FirstOrDefault(static v => !v.Proved) ?? g.First())];

        CoreFunction? HostOf(CoreFunction helper) =>
            program.Functions.Where(f => !f.IsPromise && !CoreWalk.IsPromiseHelper(f.Name) && f.Span.Start <= helper.Span.Start && f.Span.End >= helper.Span.End
                && !string.Equals(f.Name, helper.Name, StringComparison.Ordinal))
                .MinBy(static f => f.Span.Length);
    }

    private static bool InTest(CoreProgram program, CoreFunction function) =>
        function.Name.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal)
        && program.Tests.Any(test => test.Span.Start <= function.Span.Start && function.Span.End <= test.Span.End);

    private static bool IsPackageCode(CoreProgram program, CoreFunction function) =>
        function.Library is not null || program.ModuleAt(function.Span)?.IsPackage == true;

    public static IEnumerable<CoreCheck> RangeFitsOf(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.IsLemma ? [] : RuntimeChecks(function.Body).Where(static c => c.IsRangeFit);
    }

    private static AssertVerdict JudgeCheck(CoreProgram program, string owner, CoreCheck check, FunctionSummary summary, IReadOnlyList<ObligationResult> results, IReadOnlyList<LoopVerdict> loops)
    {
        if (summary.TooComplex is { } crowded)
        {
            return new AssertVerdict(owner, check, false, crowded);
        }

        var mine = results.Where(r => r.Obligation.Kind == ObligationKind.InnerCheck
            && ReferenceEquals(r.Obligation.Check, check)
            && string.Equals(r.Obligation.Function, owner, StringComparison.Ordinal)).ToList();
        if (mine.Count == 0)
        {
            return new AssertVerdict(owner, check, false, check.IsRangeFit ? Limits.NoPathToRangeFit : check.IsUnwrap ? Limits.NoPathToUnwrap : Limits.NoPathToAssert);
        }

        if (mine.FirstOrDefault(static r => r.Counterexample is not null) is { } broken)
        {
            Counterexample found = broken.Counterexample!;
            string when = found.Test is not null ? "when the test is run"
                : found.FixedCall ? "when " + found.CalledText + " is run" : "when run with " + found.Shown;
            return new AssertVerdict(owner, check, false, "it fails " + when)
            {
                Counterexample = found,
            };
        }

        if ((mine.FirstOrDefault(static r => !r.Proved && !r.ReliesOnUnproved) ?? mine.FirstOrDefault(static r => !r.Proved)) is { } failed)
        {
            return new AssertVerdict(owner, check, false, failed.Reason) { SearchInputCount = failed.SearchInputCount };
        }

        LoopVerdict? weak = loops.FirstOrDefault(l => l.Promise.IsInvariant && !l.Proved && !l.OthersRetried
            && string.Equals(l.Function, owner, StringComparison.Ordinal));
        return weak is null
            ? new AssertVerdict(owner, check, true, ProvedReason)
            : new AssertVerdict(owner, check, false, "it relies on '" + weak.Promise.Text + "' in " + program.ShownName(weak.Function) + ", which is not proved");
    }
}
