using System.Globalization;
using Agni.Core;
using Agni.Obligations;
using Agni.Prover;

namespace Agni.Fallbacks;

internal sealed class FillChoice(int variant)
{
    public const int FirstSeeded = 6;

    private FillChoice? plain;

    public int Variant { get; } = variant;

    public bool Seeded => Variant >= FirstSeeded;

    public bool Used { get; set; }

    public bool Built { get; set; }

    public bool Ran { get; set; }

    public bool Relying { get; init; }

    public bool LimitHit { get; set; }

    public bool RuleSwapped { get; set; }

    public bool KeepRuleBreaks { get; init; }

    public ValueMaker? Maker { get; set; }

    public FillChoice Plain => Variant == 0 ? this : plain ??= new FillChoice(0);
}

internal sealed class PendingFill(int position, ObligationResult result, Candidate candidate, string note, bool ranFirst, int? searchInputCount)
{
    public int Position { get; } = position;

    public ObligationResult Result { get; } = result;

    public Candidate Candidate { get; } = candidate;

    public string Note { get; } = note;

    public bool RanFirst { get; } = ranFirst;

    public int? SearchInputCount { get; } = searchInputCount;

    public int Runs { get; set; }

    public bool Done { get; set; }
}

internal sealed record FillEdges(Generated? Low, Generated? High, Generated? Large);

internal sealed partial class Replay
{
    public async Task<bool> RefillAsync(List<ObligationResult> results, CancellationToken cancellationToken)
    {
        bool changed = false;
        for (int variant = 1; variant < Counterexamples.MostFills && runs < Counterexamples.MostReplays; variant++)
        {
            foreach (PendingFill fill in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (fill.Done)
                {
                    continue;
                }

                if (runs >= Counterexamples.MostReplays)
                {
                    break;
                }

                var choice = new FillChoice(variant) { Relying = fill.Result.ReliesOnUnproved };
                Counterexample? broken = await TryExtraAsync(fill, choice, cancellationToken).ConfigureAwait(false);
                if (choice.Ran)
                {
                    fill.Runs++;
                }

                if (broken is not null)
                {
                    fill.Done = true;
                    results[fill.Position] = Broke(fill.Result, broken);
                    changed = true;
                }
            }
        }

        foreach (PendingFill fill in pending.Where(static f => !f.Done && f.Runs > 0 && !f.Result.ReliesOnUnproved))
        {
            int tried = fill.Runs + (fill.RanFirst ? 1 : 0);
            results[fill.Position] = fill.Result with
            {
                Reason = fill.Result.Reason + "; " + fill.Note + " (" + tried.ToString(CultureInfo.InvariantCulture)
                    + " different fills of the items the case does not constrain were tried)",
                SearchInputCount = fill.SearchInputCount,
            };
            changed = true;
        }

        return changed;
    }

    private async Task<Counterexample?> TryExtraAsync(PendingFill fill, FillChoice choice, CancellationToken cancellationToken)
    {
        Obligation obligation = fill.Result.Obligation;
        if (program.FindFunction(obligation.Function) is not { } function)
        {
            return null;
        }

        (List<Generated>? made, _) = await MakeAllAsync(obligation, function, fill.Candidate, choice, cancellationToken).ConfigureAwait(false);
        if (made is null || !choice.Used)
        {
            return null;
        }

        string shown = string.Join(", ", obligation.Inputs.Select((input, i) => Shown(function, input.Parameter) + " = " + made[i].Text));
        string key = obligation.Kind + "|" + obligation.Span.Start + "|" + function.Name + "|" + shown;
        if (seen.ContainsKey(key))
        {
            return null;
        }

        (Counterexample? Broken, string Note) outcome = await RunAsync(obligation, function, made, shown, choice, cancellationToken).ConfigureAwait(false);
        if (!choice.LimitHit)
        {
            seen[key] = outcome;
        }

        return outcome.Broken;
    }

    private async Task<Generated?> VariedAsync(CoreType type, CoreRangeShape? shape, int depth, FillChoice choice, CancellationToken cancellationToken)
    {
        if (choice.Seeded)
        {
            return await RandomFillAsync(type, shape, choice, cancellationToken).ConfigureAwait(false);
        }

        if (type.Kind is CoreTypeKind.Record or CoreTypeKind.Choice)
        {
            return await FillDataAsync(type, shape, depth, choice, cancellationToken).ConfigureAwait(false);
        }

        return await ProbeAsync(type, shape, depth, choice, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Generated?> ProbeAsync(CoreType type, CoreRangeShape? shape, int depth, FillChoice choice, CancellationToken cancellationToken)
    {
        switch (type.Kind)
        {
            case CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Byte or CoreTypeKind.Text:
            {
                Generated? probe;
                if (choice.Variant <= 2)
                {
                    probe = Simple(type, choice.Variant);
                }
                else
                {
                    FillEdges found = await EdgesAsync(type, shape, cancellationToken).ConfigureAwait(false);
                    probe = choice.Variant switch
                    {
                        3 => found.Low,
                        4 => found.High,
                        _ => found.Large,
                    };
                }

                return probe is not null && await MeetsAsync(probe, shape, cancellationToken).ConfigureAwait(false) ? probe : null;
            }

            case CoreTypeKind.Bool:
                return ValueMaker.OfBool(true);
            case CoreTypeKind.List or CoreTypeKind.Set:
            {
                if (await FillAsync(type.Arguments[0], shape?.Argument(0), depth + 1, choice, cancellationToken).ConfigureAwait(false) is not { } item)
                {
                    return null;
                }

                Generated made = type.Kind == CoreTypeKind.List ? ValueMaker.OfList(type, [item]) : ValueMaker.OfSet(type, [item]);
                return await MeetsAsync(made, shape, cancellationToken).ConfigureAwait(false) ? made : null;
            }

            case CoreTypeKind.Map:
            {
                if (await FillAsync(type.Arguments[0], shape?.Argument(0), depth + 1, choice, cancellationToken).ConfigureAwait(false) is not { } key
                    || await FillAsync(type.Arguments[1], shape?.Argument(1), depth + 1, choice, cancellationToken).ConfigureAwait(false) is not { } item)
                {
                    return null;
                }

                Generated made = ValueMaker.OfMap(type, [key, item]);
                return await MeetsAsync(made, shape, cancellationToken).ConfigureAwait(false) ? made : null;
            }

            default:
                return null;
        }
    }

    private static Generated? Simple(CoreType type, int variant) => type.Kind switch
    {
        CoreTypeKind.IntType => ValueMaker.OfInt(variant == 1 ? 1 : -1),
        CoreTypeKind.FloatType => ValueMaker.OfFloat(variant == 1 ? 1.0 : -1.0),
        CoreTypeKind.Byte => ValueMaker.OfByte(variant == 1 ? (byte)1 : (byte)254),
        CoreTypeKind.Text => ValueMaker.OfText(variant == 1 ? "a" : "-1"),
        _ => null,
    };

    private async Task<FillEdges> EdgesAsync(CoreType type, CoreRangeShape? shape, CancellationToken cancellationToken)
    {
        string key = type.Kind + "|" + (shape?.Range ?? string.Empty);
        if (edges.TryGetValue(key, out FillEdges? known))
        {
            return known;
        }

        var passing = new List<Generated>();
        foreach (Generated candidate in Pool(type, shape))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await MeetsAsync(candidate, shape, cancellationToken).ConfigureAwait(false))
            {
                passing.Add(candidate);
            }
        }

        Generated? large = null;
        foreach (Generated candidate in LargeValues(type))
        {
            if (await MeetsAsync(candidate, shape, cancellationToken).ConfigureAwait(false))
            {
                large = candidate;
                break;
            }
        }

        var made = new FillEdges(passing.FirstOrDefault(), passing.LastOrDefault(), large);
        edges[key] = made;
        return made;
    }

    private IEnumerable<Generated> Pool(CoreType type, CoreRangeShape? shape)
    {
        CoreConstant[] constants = [.. RangeConstants(shape?.Range, type)];
        switch (type.Kind)
        {
            case CoreTypeKind.IntType:
            {
                var numbers = new SortedSet<long>
                {
                    long.MinValue, int.MinValue, -1_000_000_000, -1_000, -100, -10, -2, -1, 0, 1, 2, 10, 100, 1_000, 1_000_000_000, int.MaxValue, long.MaxValue,
                };
                foreach (long number in constants.Select(static c => c.Value).OfType<long>())
                {
                    numbers.Add(number);
                    if (number > long.MinValue)
                    {
                        numbers.Add(number - 1);
                    }

                    if (number < long.MaxValue)
                    {
                        numbers.Add(number + 1);
                    }
                }

                return numbers.Select(static n => ValueMaker.OfInt(n));
            }

            case CoreTypeKind.FloatType:
            {
                var numbers = new SortedSet<double> { -double.MaxValue, -1e9, -1_000.0, -1.0, -0.5, 0.0, 0.5, 1.0, 1_000.0, 1e9, double.MaxValue };
                foreach (double number in constants.Select(static c => c.Value).OfType<double>().Where(static d => double.IsFinite(d)))
                {
                    numbers.Add(number);
                    numbers.Add(Math.BitDecrement(number));
                    numbers.Add(Math.BitIncrement(number));
                }

                return numbers.Select(static n => ValueMaker.OfFloat(n));
            }

            case CoreTypeKind.Byte:
                return shape?.Range is null
                    ? [ValueMaker.OfByte(byte.MinValue), ValueMaker.OfByte(byte.MaxValue)]
                    : Enumerable.Range(byte.MinValue, byte.MaxValue + 1).Select(static n => ValueMaker.OfByte((byte)n));
            case CoreTypeKind.Text:
            {
                var words = new HashSet<string>(StringComparer.Ordinal) { string.Empty, "a", "-1", "0", " ", "abc", new string('a', 64) };
                foreach (string text in constants.Select(static c => c.Value).OfType<string>())
                {
                    words.Add(text);
                }

                return words.OrderBy(static w => w.Length).ThenBy(static w => w, StringComparer.Ordinal).Select(static w => ValueMaker.OfText(w));
            }

            default:
                return [];
        }
    }

    private static IEnumerable<Generated> LargeValues(CoreType type) => type.Kind switch
    {
        CoreTypeKind.IntType => [ValueMaker.OfInt(1_000_000_000), ValueMaker.OfInt(1_000_000), ValueMaker.OfInt(1_000)],
        CoreTypeKind.FloatType => [ValueMaker.OfFloat(1e9), ValueMaker.OfFloat(1e6), ValueMaker.OfFloat(1_000.0)],
        CoreTypeKind.Byte => [ValueMaker.OfByte(200), ValueMaker.OfByte(128)],
        CoreTypeKind.Text => [ValueMaker.OfText(new string('a', 100)), ValueMaker.OfText(new string('a', 16))],
        _ => [],
    };

    private IEnumerable<CoreConstant> RangeConstants(string? rangeName, CoreType type)
    {
        int steps = 0;
        CoreRangeType? range = rangeName is null ? null : program.RangeTypes.FirstOrDefault(r => string.Equals(r.Name, rangeName, StringComparison.Ordinal));
        while (range is not null && steps++ < MostRangeParents)
        {
            if (program.FindFunction(range.Helper) is { } helper)
            {
                foreach (CoreConstant constant in helper.Body.OfType<CoreJump>()
                    .Where(static jump => jump.Value is not null)
                    .SelectMany(static jump => ValueMaker.Constants(jump.Value!))
                    .Where(c => c.Type == type))
                {
                    yield return constant;
                }
            }

            string? parent = range.Parent;
            range = parent is null ? null : program.RangeTypes.FirstOrDefault(r => string.Equals(r.Name, parent, StringComparison.Ordinal));
        }
    }
}
