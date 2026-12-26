using Agni.Core;

namespace Agni.Obligations;

public static class WrittenVerdicts
{
    public static VerificationReport ForReport(CoreProgram program, VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        var variants = program.Functions.Where(static f => f.SpecializedFrom is not null)
            .ToDictionary(static f => f.Name, static f => f.SpecializedFrom!, StringComparer.Ordinal);
        if (variants.Count == 0)
        {
            return report;
        }

        string Written(string function) => variants.GetValueOrDefault(function) ?? function;

        return report with
        {
            Functions = [.. report.Functions.GroupBy(f => Written(f.Name), StringComparer.Ordinal)
                .Select(g => g.FirstOrDefault(f => f.Name == g.Key) ?? g.First() with { Name = g.Key })],
            Promises = Merge(report.Promises, p => (Written(p.Function), p.Promise.Span, p.Promise.Kind, p.Promise.Text, p.IsTwin),
                static p => p.Function, static p => Rank(p.IsBroken, p.Proved, p.Bound, p.NoCaller)),
            Loops = Merge(report.Loops, l => (Written(l.Function), l.Promise.Span, l.Promise.IsInvariant, l.Promise.Text),
                static l => l.Function, static l => Rank(l.IsBroken, l.Proved)),
            Overflows = Merge(report.Overflows, o => (Written(o.Function), o.Operation.Span, o.Operation.Operation),
                static o => o.Function, static o => Rank(o.IsBroken, o.Proved, o.Bound)),
            Asserts = Checks(report.Asserts),
            RangeFits = Checks(report.RangeFits),
            Unwraps = Checks(report.Unwraps),
            ExitCodes = Checks(report.ExitCodes),
            DotNetCalls = [.. report.DotNetCalls.Select(c => c with { Function = Written(c.Function) }).DistinctBy(static c => (c.Function, c.Call.Span))],
            Keepers = Merge(report.Keepers, k => (Written(k.Function), k.Check.Span, k.Check.Promiser, k.Check.Description, k.Check.Kind),
                static k => k.Function, static k => Rank(k.IsBroken, k.Proved, k.Bound)),
            ProofSteps = Merge(report.ProofSteps, s => (Written(s.Function), s.Span, s.Position, s.Kind, s.Text),
                static s => s.Function, static s => Rank(false, s.Proved)),
        };

        IReadOnlyList<AssertVerdict> Checks(IReadOnlyList<AssertVerdict> checks) =>
            Merge(checks, a => (Written(a.Function), a.Check.Span, a.Check.Promiser, a.Check.Description, a.Check.RangeParameter),
                static a => a.Function, static a => Rank(a.IsBroken, a.Proved, a.Bound));
    }

    private static IReadOnlyList<T> Merge<T, TKey>(IReadOnlyList<T> entries, Func<T, TKey> key, Func<T, string> name, Func<T, int> rank)
    {
        return [.. entries.GroupBy(key).SelectMany<IGrouping<TKey, T>, T>(group => group.Select(name).Distinct(StringComparer.Ordinal).Skip(1).Any()
            ? new[] { group.MinBy(rank)! }
            : group)];
    }

    private static int Rank(bool broken, bool proved, int? bound = null, bool noCaller = false) =>
        broken ? 0 : noCaller ? 4 : proved ? 3 : bound is null ? 1 : 2;
}
