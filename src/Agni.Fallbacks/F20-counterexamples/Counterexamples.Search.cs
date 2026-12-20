using System.Globalization;
using Agni.Core;
using Agni.Obligations;
using Agni.Prover;

namespace Agni.Fallbacks;

internal sealed record SearchSlot(IReadOnlyList<Generated> Values, int Plain);

internal sealed record SearchOutcome(Counterexample? Broken, int Tried);

internal sealed partial class Replay
{
    private const int MostPlainTuples = 4_096;

    private const int MostSpecialTuples = 1_024;

    private const int MostSkippedTuples = 200_000;

    private const long MostSearchSteps = 4_000_000;

    private const long MostFileSearchSteps = 40_000_000;

    private const int MostSearchConfirms = 8;

    private long searchSteps;

    private static bool Searchable(Obligation obligation) =>
        obligation.Inputs.Any(static input => input.Shape is FloatInput or TextInput);

    private static bool Special(Generated value) => value.Value is double number && !double.IsFinite(number);

    private async Task<SearchOutcome> SearchAsync(Obligation obligation, Candidate candidate, bool special, CancellationToken cancellationToken)
    {
        if (program.FindFunction(obligation.Function) is not { } function || function.IsAsync || function.TypeParameters.Count > 0
            || reach.Reaches(function.Name) || function.Parameters.Any(static p => p.Type.Kind == CoreTypeKind.Captures)
            || searchSteps >= MostFileSearchSteps)
        {
            return new SearchOutcome(null, 0);
        }

        List<SearchSlot>? slots = await SlotsAsync(obligation, function, candidate, cancellationToken).ConfigureAwait(false);
        if (slots is null)
        {
            return new SearchOutcome(null, 0);
        }

        List<int[]> tuples = Tuples(slots, special);
        string[] requires = [.. function.Promises.Where(static p => p.Kind == CorePromiseKind.Requires).Select(static p => p.Helper)];
        int from = 0;
        int tried = 0;
        long budget = Math.Min(MostSearchSteps, MostFileSearchSteps - searchSteps);
        for (int confirm = 0; confirm < MostSearchConfirms && from < tuples.Count && budget > 0; confirm++)
        {
            (int found, int screened, long steps) = await CoreInterpreter.ScreenAsync(
                program, call => Screen(call, obligation, function.Name, requires, slots, tuples, from, budget, cancellationToken), cancellationToken).ConfigureAwait(false);
            tried += screened;
            budget -= steps;
            searchSteps += steps;
            if (found < 0)
            {
                break;
            }

            List<Generated> made = Made(slots, tuples[found]);
            string shown = string.Join(", ", obligation.Inputs.Select((input, i) => Shown(function, input.Parameter) + " = " + made[i].Text));
            (Counterexample? broken, _) = await RunAsync(obligation, function, made, shown, new FillChoice(0), cancellationToken).ConfigureAwait(false);
            if (broken is not null)
            {
                return new SearchOutcome(broken, tried);
            }

            from = found + 1;
        }

        return new SearchOutcome(null, tried);
    }

    private (int Found, int Screened, long Steps) Screen(
        CoreScreenCall call, Obligation obligation, string function, string[] requires, List<SearchSlot> slots, List<int[]> tuples, int from, long budget, CancellationToken cancellationToken)
    {
        long steps = 0;
        int screened = 0;
        for (int t = from; t < tuples.Count && steps < budget; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            screened++;
            object[] values = [.. Made(slots, tuples[t]).Select(static m => m.Value!)];
            bool allowed = true;
            foreach (string helper in requires)
            {
                CoreRunResult check = call(helper, values, Math.Min(Counterexamples.StepBudget, budget - steps));
                steps += check.Steps;
                if (check.Outcome != CoreRunOutcome.Finished || check.Value is not true)
                {
                    allowed = false;
                    break;
                }
            }

            if (!allowed || steps >= budget)
            {
                continue;
            }

            CoreRunResult run = call(function, values, Math.Min(Counterexamples.StepBudget, budget - steps));
            steps += run.Steps;
            string stop = (run.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
            if (run.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, stop, run.TextIndexPromise))
            {
                return (t, screened, steps);
            }
        }

        return (-1, screened, steps);
    }

    private async Task<List<SearchSlot>?> SlotsAsync(Obligation obligation, CoreFunction function, Candidate candidate, CancellationToken cancellationToken)
    {
        object[] written = [.. Written(function)];
        var slots = new List<SearchSlot>(obligation.Inputs.Count);
        foreach (ParameterInput input in obligation.Inputs)
        {
            CoreRangeShape? range = RangeShapeOf(input.Parameter);
            IEnumerable<Generated> values;
            if (input.Shape is FloatInput)
            {
                double[] constants = [.. written.OfType<double>().Concat(RangeConstants(range?.Range, CoreType.FloatType).Select(static c => c.Value).OfType<double>())];
                values = SearchValues.FloatsWith(constants).Select(Decimal);
            }
            else if (input.Shape is TextInput)
            {
                string[] texts = [.. written.OfType<string>().Concat(RangeConstants(range?.Range, CoreType.Text).Select(static c => c.Value).OfType<string>())];
                values = SearchValues.Texts(texts).Select(static t => ValueMaker.OfText(t));
            }
            else
            {
                MadeInput fixedInput = await MakeAsync(input.Shape, range, candidate, new FillChoice(0), cancellationToken).ConfigureAwait(false);
                if (fixedInput.Value is not { } held)
                {
                    return null;
                }

                slots.Add(new SearchSlot([held], 1));
                continue;
            }

            var kept = new List<Generated>();
            foreach (Generated value in values)
            {
                if (await MeetsAsync(value, range, cancellationToken).ConfigureAwait(false))
                {
                    kept.Add(value);
                }
            }

            if (kept.Count == 0)
            {
                return null;
            }

            slots.Add(new SearchSlot(kept, kept.Count(static v => !Special(v))));
        }

        return slots;
    }

    private static List<int[]> Tuples(List<SearchSlot> slots, bool special)
    {
        int[] sizes = [.. slots.Select(s => special ? s.Values.Count : s.Plain)];
        int most = special ? MostSpecialTuples : MostPlainTuples;
        var tuples = new List<int[]>();
        int skipped = 0;
        foreach (int[] ranks in RankOrder.Tuples(sizes))
        {
            bool hasSpecial = false;
            for (int i = 0; i < ranks.Length; i++)
            {
                hasSpecial |= ranks[i] >= slots[i].Plain;
            }

            if (special && !hasSpecial)
            {
                if (++skipped > MostSkippedTuples)
                {
                    break;
                }

                continue;
            }

            tuples.Add(ranks);
            if (tuples.Count >= most)
            {
                break;
            }
        }

        return tuples;
    }

    private static List<Generated> Made(List<SearchSlot> slots, int[] ranks) => [.. slots.Select((slot, i) => slot.Values[ranks[i]])];

    private IEnumerable<object> Written(CoreFunction function)
    {
        IEnumerable<CoreFunction> parts = [function, .. function.Promises.Select(p => program.FindFunction(p.Helper)).OfType<CoreFunction>()];
        return parts.SelectMany(static f => Statements(f.Body)).SelectMany(ValueMaker.Constants)
            .Select(static c => c.Value).Where(static v => v is string or double);
    }

    private static IEnumerable<CoreExpression> Statements(IReadOnlyList<CoreStatement> statements)
    {
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreSet set:
                    yield return set.Value;
                    break;
                case CoreDo done:
                    yield return done.Value;
                    break;
                case CoreJump { Value: { } value }:
                    yield return value;
                    break;
                case CoreCheck check:
                    yield return check.Condition;
                    break;
                case CoreIf branch:
                    yield return branch.Condition;
                    foreach (CoreExpression inner in Statements([.. branch.Then, .. branch.Else]))
                    {
                        yield return inner;
                    }

                    break;
                case CoreLoop loop:
                    yield return loop.Condition;
                    foreach (CoreExpression inner in Statements([.. loop.Before, .. loop.Body, .. loop.Next]))
                    {
                        yield return inner;
                    }

                    break;
                default:
                    break;
            }
        }
    }

    private static string SearchNote(string function, int tried) =>
        "a search also ran " + function + " with " + tried.ToString(CultureInfo.InvariantCulture)
        + " input combinations, nearest zero and shortest first, with infinities and NaN last, and none broke it";
}
