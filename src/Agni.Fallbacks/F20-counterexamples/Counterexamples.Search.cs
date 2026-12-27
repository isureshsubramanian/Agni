using System.Globalization;
using Agni.Core;
using Agni.Obligations;
using Agni.Prover;

namespace Agni.Fallbacks;

internal sealed record SearchSlot(IReadOnlyList<Generated> Values, int Plain);

internal sealed record SearchOutcome(Counterexample? Broken, IReadOnlyList<string> Tried);

internal sealed partial class Replay
{
    private const int MostPlainTuples = 4_096;

    private const int MostSpecialTuples = 1_024;

    private const int MostSkippedTuples = 200_000;

    private const long MostSearchSteps = 4_000_000;

    private const long MostFileSearchSteps = 40_000_000;

    private const int MostSearchConfirms = 8;

    private const int MostCollectionVariants = 16;

    private long searchSteps;

    private bool Searchable(Obligation obligation) =>
        obligation.Inputs.Any(static input => input.Shape is FloatInput or TextInput or LimitedInput
            || InputShapes.HasDecimal(input.Shape) || HasCollection(input.Shape))
        || NumbersSearched(obligation)
        || (obligation.Inputs.Any(static input => input.Shape is DataInput)
            && program.FindFunction(obligation.Function) is { } function
            && SearchBodies(obligation, function).SelectMany(static bodies => bodies).SelectMany(FieldComparisons).Any());

    private static bool HasCollection(InputShape shape) => shape.Type.Kind is CoreTypeKind.Map or CoreTypeKind.Set
        || shape is DataInput data && data.Fields.SelectMany(static fields => fields).Any(HasCollection);

    private bool NumbersSearched(Obligation obligation) =>
        obligation.Inputs.Any(static input => input.Shape is NumberInput)
        && program.FindFunction(obligation.Function) is { } function
        && SearchBodies(obligation, function).Any(bodies => Statements(bodies[0].Body).Any(e => HidesCase(e)));

    private bool HidesCase(CoreExpression expression) => expression switch
    {
        CoreCall call => (program.FindFunction(call.Function) is { IsLemma: false } callee && !callee.Name.Contains('$', StringComparison.Ordinal))
            || call.Arguments.Any(HidesCase),
        CorePrimitive { Operation: CoreOperation.DivideInt or CoreOperation.RemainderInt, Arguments: [_, var divisor] } primitive =>
            divisor is not CoreConstant || primitive.Arguments.Any(HidesCase),
        CorePrimitive { Operation: CoreOperation.CallValue } => true,
        CorePrimitive primitive => primitive.Arguments.Any(HidesCase),
        CoreChoose choice => HidesCase(choice.Condition) || HidesCase(choice.WhenTrue) || HidesCase(choice.WhenFalse),
        _ => false,
    };

    private IEnumerable<Generated> NumberValues(NumberInput number, Candidate candidate, CoreRangeShape? range, IReadOnlyList<CoreConstant> constants)
    {
        var numbers = new List<long>();
        void Add(long value)
        {
            if (!numbers.Contains(value))
            {
                numbers.Add(value);
            }
        }

        if (candidate.Numbers.TryGetValue(number.Name, out var chosen) && chosen >= long.MinValue && chosen <= long.MaxValue)
        {
            Add((long)chosen);
        }

        for (long small = 0; small <= MostSmallNumber; small++)
        {
            Add(small);
            Add(-small);
        }

        IEnumerable<long> written = constants.Concat(RangeConstants(range?.Range, number.Type))
            .Where(static c => c.Value is long or byte)
            .Select(static c => c.Value is byte small ? small : (long)c.Value);
        foreach (long value in written.ToList())
        {
            Add(value);
            if (value > long.MinValue)
            {
                Add(value - 1);
            }

            if (value < long.MaxValue)
            {
                Add(value + 1);
            }
        }

        Add(long.MaxValue);
        Add(long.MinValue);
        return number.Type.Kind == CoreTypeKind.Byte
            ? numbers.Where(static n => n is >= byte.MinValue and <= byte.MaxValue).Select(static n => ValueMaker.OfByte((byte)n))
            : numbers.Select(ValueMaker.OfInt);
    }

    private const int MostSmallNumber = 16;

    private static bool Special(Generated value) => (value.Value is double number && !double.IsFinite(number)) || value.Parts.Any(Special);

    private async Task<SearchOutcome> SearchAsync(Obligation obligation, Candidate candidate, bool special, bool relying, CancellationToken cancellationToken)
    {
        if (program.FindFunction(obligation.Function) is not { } function || !ValueMaker.HasExamples(function)
            || reach.Reaches(function.Name) || function.Parameters.Any(static p => p.Type.Kind == CoreTypeKind.Captures)
            || searchSteps >= MostFileSearchSteps)
        {
            return new SearchOutcome(null, []);
        }

        List<SearchSlot>? slots = await SlotsAsync(obligation, function, candidate, cancellationToken).ConfigureAwait(false);
        if (slots is null)
        {
            return new SearchOutcome(null, []);
        }

        List<int[]> tuples = Tuples(slots, special);
        CorePromise[] requires = [.. function.Promises.Concat(function.InheritedPromises).Where(static p => p.Kind == CorePromiseKind.Requires)];
        CoreProgram screenProgram = function.IsSequence ? WithSequenceReplay(program, function) : program;
        string screenFunction = function.IsSequence ? SequenceReplayName : function.Name;
        CoreFunction? simple = ComparedTwin(obligation, function);
        string? simpleFunction = null;
        if (simple is not null)
        {
            (screenProgram, screenFunction) = TwinReplay.Prepare(program, function);
            (screenProgram, simpleFunction) = TwinReplay.Prepare(screenProgram, simple);
        }

        int from = 0;
        var tried = new List<string>();
        long budget = Math.Min(MostSearchSteps, MostFileSearchSteps - searchSteps);
        for (int confirm = 0; confirm < MostSearchConfirms && from < tuples.Count && budget > 0; confirm++)
        {
            (int found, long steps) = await CoreInterpreter.ScreenAsync(
                screenProgram, PassOver(obligation, relying), call => Screen(call, obligation, function, screenFunction, simple, simpleFunction, requires, slots, tuples, from, budget, tried, cancellationToken), cancellationToken).ConfigureAwait(false);
            budget -= steps;
            searchSteps += steps;
            if (found < 0)
            {
                break;
            }

            List<Generated> made = Made(slots, tuples[found]);
            string shown = tried[^1];
            (Counterexample? broken, _) = await RunAsync(obligation, function, made, shown, new FillChoice(0) { Relying = relying }, cancellationToken).ConfigureAwait(false);
            if (broken is not null)
            {
                return new SearchOutcome(broken, tried);
            }

            from = found + 1;
        }

        return new SearchOutcome(null, tried);
    }

    private (int Found, long Steps) Screen(
        CoreScreenCall call, Obligation obligation, CoreFunction function, string screenFunction, CoreFunction? simple, string? simpleFunction, CorePromise[] requires, List<SearchSlot> slots, List<int[]> tuples, int from, long budget, List<string> tried, CancellationToken cancellationToken)
    {
        long steps = 0;
        for (int t = from; t < tuples.Count && steps < budget; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<Generated> made = Made(slots, tuples[t]);
            if (!ValueMaker.ConsistentTypes(function, made))
            {
                continue;
            }

            object[] values = [.. made.Select(static m => m.Value!)];
            bool allowed = true;
            foreach (CorePromise promise in requires)
            {
                CoreRunResult check = call(promise.Helper, function.InheritedPromises.Contains(promise) ? values[1..] : values, Math.Min(Counterexamples.StepBudget, budget - steps));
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

            CoreRunResult run = call(screenFunction, simple is null ? values : KeeperInputs.CopyAll(values), Math.Min(Counterexamples.StepBudget, budget - steps));
            tried.Add(string.Join(", ", obligation.Inputs.Select((input, i) => Shown(function, input.Parameter) + " = " + made[i].Text)));
            steps += run.Steps;
            if (simple is not null && simpleFunction is not null)
            {
                CoreRunResult other = call(simpleFunction, KeeperInputs.CopyAll(values), Math.Min(Counterexamples.StepBudget, Math.Max(1, budget - steps)));
                steps += other.Steps;
                if (TwinReplay.Judge(function, simple, run, other).Difference is not null)
                {
                    return (t, steps);
                }

                continue;
            }

            string stop = (run.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
            if (run.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, stop, run.TextIndexPromise))
            {
                return (t, steps);
            }
        }

        return (-1, steps);
    }

    private CoreFunction? ComparedTwin(Obligation obligation, CoreFunction function) =>
        obligation.Kind == ObligationKind.Twin && TwinPromises.SimpleOf(program, function) is { } simple
            && TwinReplay.Unsupported(simple, reach) is null && !function.IsAsync && function.IsSequence == simple.IsSequence
            && TwinReplay.SupportsReturnEquality(program, function)
            && function.Parameters.All(p => p.Kind != CoreLocalKind.MutParameter || TwinReplay.SupportsEquality(program, p.Type))
            ? simple : null;

    private const int MostErrorsSearched = 4;

    private async Task<List<SearchSlot>?> SlotsAsync(Obligation obligation, CoreFunction function, Candidate candidate, CancellationToken cancellationToken)
    {
        CoreFunction[][] searchBodies = SearchBodies(obligation, function);
        var comparedFields = searchBodies.SelectMany(static bodies => bodies).SelectMany(FieldComparisons)
            .ToLookup(static comparison => comparison.Field, static comparison => comparison.Value);
        CoreConstant[][] written = [.. searchBodies.Select(bodies => bodies.SelectMany(WrittenConstants).ToArray())];
        var slots = new List<SearchSlot>(obligation.Inputs.Count);
        foreach (ParameterInput input in obligation.Inputs)
        {
            CoreRangeShape? range = RangeShapeOf(input.Parameter);
            IEnumerable<Generated> values;
            if (input.Shape is FloatInput)
            {
                values = Shared(written.Select(constants => SearchValues.FloatsWith(
                    constants.Concat(RangeConstants(range?.Range, CoreType.FloatType)).Select(static c => c.Value).OfType<double>()).Select(Decimal)));
            }
            else if (input.Shape is TextInput)
            {
                values = Shared(written.Select(constants => SearchValues.Texts(
                    constants.Concat(RangeConstants(range?.Range, CoreType.Text)).Select(static c => c.Value).OfType<string>()).Select(static t => ValueMaker.OfText(t))));
            }
            else if (input.Shape is LimitedInput)
            {
                values = ConcreteValues(input.Shape.Type);
            }
            else if (HasCollection(input.Shape))
            {
                values = await CollectionValuesAsync(input.Shape, range, candidate, [.. InTurn(written.Select(static constants => constants.Select(static c => c.Value)))], cancellationToken).ConfigureAwait(false);
                if (InputShapes.HasDecimal(input.Shape) && values.FirstOrDefault() is { } initial)
                {
                    values = DecimalVariants(initial).Concat(values.Skip(1));
                }

                if (values.FirstOrDefault() is { } first)
                {
                    values = values.Concat(FieldVariants(first, comparedFields)).DistinctBy(static value => value.Text);
                }
            }
            else if (input.Shape is NumberInput number && number.Type.Kind is CoreTypeKind.IntType or CoreTypeKind.Byte && NumbersSearched(obligation))
            {
                values = Shared(written.Select(constants => NumberValues(number, candidate, range, constants)));
            }
            else
            {
                MadeInput fixedInput = await MakeAsync(input.Shape, range, candidate, new FillChoice(0), cancellationToken).ConfigureAwait(false);
                if (fixedInput.Value is not { } held)
                {
                    return null;
                }

                values = (InputShapes.HasDecimal(input.Shape) ? DecimalVariants(held) : [held])
                    .Concat(FieldVariants(held, comparedFields)).DistinctBy(static value => value.Text);
            }

            var made = new List<Generated>();
            foreach (Generated value in values)
            {
                if (!RealErrors.Holds(value))
                {
                    made.Add(value);
                    continue;
                }

                RealErrors errors = await RealErrors.ForAsync(program, cancellationToken).ConfigureAwait(false);
                made.AddRange(errors.InPlaceOf([value]).Take(MostErrorsSearched).Select(static one => one[0]));
            }

            var kept = new List<Generated>();
            foreach (Generated value in made.Any(RealErrors.Holds) ? made.DistinctBy(static value => value.Text) : made)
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

            var sorted = kept.OrderBy(Special).ToList();
            slots.Add(new SearchSlot(sorted, sorted.Count(static v => !Special(v))));
        }

        return slots;
    }

    private async Task<IReadOnlyList<Generated>> CollectionValuesAsync(
        InputShape shape, CoreRangeShape? range, Candidate candidate, IReadOnlyList<object> literals, CancellationToken cancellationToken)
    {
        var values = new List<Generated>();
        for (int variant = 0; variant < MostCollectionVariants; variant++)
        {
            var choice = new FillChoice(variant);
            MadeInput made = await MakeAsync(shape, range, candidate, choice, cancellationToken).ConfigureAwait(false);
            if (made.Value is { } value)
            {
                values.Add(value);
            }
        }

        bool isSet = shape.Type.Kind == CoreTypeKind.Set;
        bool isMap = shape.Type.Kind == CoreTypeKind.Map;
        if (isSet || isMap)
        {
            Generated? item = isMap
                ? await FillAsync(shape.Type.Arguments[1], range?.Argument(1), 0, new FillChoice(0), cancellationToken).ConfigureAwait(false)
                : null;
            var maker = new ValueMaker(program, new SplitMix(FillSeed));
            if (isSet)
            {
                for (int i = 0; i < MostCollectionVariants; i++)
                {
                    values.Add(maker.Make(shape.Type, 8, range));
                }
            }

            CoreType keyType = shape.Type.Arguments[0];
            foreach (object literal in literals.Distinct())
            {
                Generated? key = literal switch
                {
                    long n when keyType == CoreType.IntType => ValueMaker.OfInt(n),
                    byte n when keyType == CoreType.Byte => ValueMaker.OfByte(n),
                    bool flag when keyType == CoreType.Bool => ValueMaker.OfBool(flag),
                    string text when keyType == CoreType.Text => ValueMaker.OfText(text),
                    _ => null,
                };
                if (key is not null && (isSet || item is not null))
                {
                    values.Add(isSet ? ValueMaker.OfSet(shape.Type, [key]) : ValueMaker.OfMap(shape.Type, [key, item!]));
                }
            }
        }

        return [.. values.DistinctBy(static value => value.Text).Take(MostCollectionVariants * 3)];
    }

    private IEnumerable<Generated> ConcreteValues(CoreType type)
    {
        var maker = new ValueMaker(program, new SplitMix(FillSeed));
        CoreType[] choices = [.. ValueMaker.Choices(type, program)];
        if (choices is [{ Kind: CoreTypeKind.IntType }])
        {
            return SearchValues.Integers.Select(ValueMaker.OfInt);
        }

        return Enumerable.Range(0, 8).SelectMany(sample => choices.Select(choice => Sample(choice, sample)).OfType<Generated>());

        Generated? Sample(CoreType choice, int sample)
        {
            try
            {
                return maker.Make(choice, sample + 1);
            }
            catch (CannotGenerateException)
            {
                return null;
            }
        }
    }

    private static IEnumerable<Generated> DecimalVariants(Generated original)
    {
        yield return original;
        if (original.Data is not { } data || original.Case is not { } made || original.Type is not { } type)
        {
            yield break;
        }

        for (int i = 0; i < original.Parts.Count; i++)
        {
            Generated field = original.Parts[i];
            IEnumerable<Generated> replacements = field.Value is double
                ? SearchValues.FloatsWith([]).Select(Decimal)
                : DecimalVariants(field).Skip(1);
            foreach (Generated replacement in replacements)
            {
                Generated[] fields = [.. original.Parts];
                fields[i] = replacement;
                yield return ValueMaker.OfData(type, data, made, fields);
            }
        }
    }

    private static IEnumerable<((CoreType Type, string Case, int Index) Field, Generated Value)> FieldComparisons(CoreFunction function)
    {
        foreach (CorePrimitive comparison in Statements(function.Body).SelectMany(SearchParts).OfType<CorePrimitive>())
        {
            if (comparison.Operation is not (CoreOperation.Equal or CoreOperation.NotEqual or CoreOperation.Less
                or CoreOperation.LessEqual or CoreOperation.Greater or CoreOperation.GreaterEqual)
                || comparison.Arguments is not [var left, var right])
            {
                continue;
            }

            if (left is not CoreGetField)
            {
                (left, right) = (right, left);
            }

            if (left is CoreGetField field && ComparedNumber(right) is { } value)
            {
                yield return ((field.Value.Type, field.Case, field.Field), value);
            }
        }
    }

    private static Generated? ComparedNumber(CoreExpression expression) => expression switch
    {
        CoreConstant { Value: double number } => Decimal(number),
        CoreConstant { Value: long number } => ValueMaker.OfInt(number),
        CoreConstant { Value: byte number } => ValueMaker.OfByte(number),
        CorePrimitive { Operation: CoreOperation.NegateFloat, Arguments: [CoreConstant { Value: double number }] } => Decimal(-number),
        CorePrimitive { Operation: CoreOperation.NegateInt, Arguments: [CoreConstant { Value: long number }] }
            when number != long.MinValue => ValueMaker.OfInt(-number),
        _ => null,
    };

    private static IEnumerable<Generated> FieldVariants(
        Generated original, ILookup<(CoreType Type, string Case, int Index), Generated> comparedFields) =>
        ReplaceFields(original, comparedFields, 1).Concat(ReplaceFields(original, comparedFields, 2).Take(MostPlainTuples));

    private static IEnumerable<Generated> ReplaceFields(
        Generated original, ILookup<(CoreType Type, string Case, int Index), Generated> comparedFields, int changes)
    {
        if (original is not { Data: { } data, Case: { } made, Type: { } type })
        {
            yield break;
        }

        IEnumerable<Generated> Single(int field) => comparedFields[(type, made.Name, field)]
            .Concat(ReplaceFields(original.Parts[field], comparedFields, 1));

        for (int i = 0; i < original.Parts.Count; i++)
        {
            if (changes == 1)
            {
                foreach (Generated replacement in Single(i))
                {
                    Generated[] fields = [.. original.Parts];
                    fields[i] = replacement;
                    yield return ValueMaker.OfData(type, data, made, fields);
                }

                continue;
            }

            foreach (Generated replacement in ReplaceFields(original.Parts[i], comparedFields, 2))
            {
                Generated[] fields = [.. original.Parts];
                fields[i] = replacement;
                yield return ValueMaker.OfData(type, data, made, fields);
            }

            for (int j = i + 1; j < original.Parts.Count; j++)
            {
                foreach (Generated left in Single(i))
                {
                    foreach (Generated right in Single(j))
                    {
                        Generated[] fields = [.. original.Parts];
                        fields[i] = left;
                        fields[j] = right;
                        yield return ValueMaker.OfData(type, data, made, fields);
                    }
                }
            }
        }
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

    private static IEnumerable<Generated> Shared(IEnumerable<IEnumerable<Generated>> lists) =>
        InTurn(lists).DistinctBy(static value => value.Text);

    private static IEnumerable<T> InTurn<T>(IEnumerable<IEnumerable<T>> lists)
    {
        T[][] all = [.. lists.Select(static list => list.ToArray())];
        for (int i = 0; i < all.Max(static list => list.Length); i++)
        {
            foreach (T[] list in all.Where(list => i < list.Length))
            {
                yield return list[i];
            }
        }
    }

    private CoreFunction[][] SearchBodies(Obligation obligation, CoreFunction function) =>
        ComparedTwin(obligation, function) is { } simple ? [WithHelpers(function), WithHelpers(simple)] : [WithHelpers(function)];

    private CoreFunction[] WithHelpers(CoreFunction function)
    {
        var found = new List<CoreFunction> { function };
        var seenNames = new HashSet<string>(StringComparer.Ordinal) { function.Name };
        for (int i = 0; i < found.Count; i++)
        {
            foreach (CoreCall call in Statements(found[i].Body).SelectMany(SearchParts).OfType<CoreCall>())
            {
                if (seenNames.Add(call.Function) && !call.Function.Contains('$', StringComparison.Ordinal)
                    && program.FindFunction(call.Function) is { IsLemma: false } helper)
                {
                    found.Add(helper);
                }
            }
        }

        return [.. found];
    }

    private IEnumerable<CoreConstant> WrittenConstants(CoreFunction function)
    {
        IEnumerable<CoreFunction> parts = [function, .. function.Promises.Concat(function.InheritedPromises)
            .Select(p => program.FindFunction(p.Helper)).OfType<CoreFunction>()];
        return parts.SelectMany(static f => Statements(f.Body)).SelectMany(SearchParts).OfType<CoreConstant>();
    }

    private static IEnumerable<CoreExpression> SearchParts(CoreExpression expression) =>
        SearchChildren(expression).SelectMany(SearchParts).Prepend(expression);

    private static IEnumerable<CoreExpression> SearchChildren(CoreExpression expression) => expression switch
    {
        CorePrimitive primitive => ValueMaker.WrittenParts(primitive),
        CoreChoose choice => [choice.Condition, choice.WhenTrue, choice.WhenFalse],
        CoreCall call => call.Arguments,
        CoreInterfaceCall call => [call.Target, .. call.Arguments],
        CoreForeignCall call => call.Arguments,
        CoreAwait awaited => [awaited.Call],
        CoreDatabaseCall call => [.. new[] { call.Database, call.Values, call.Most }.OfType<CoreExpression>()],
        CoreDatabaseValue value => value.Arguments,
        CoreConstruct made => made.Fields,
        CoreGetField field => [field.Value],
        CoreIsCase check => [check.Value],
        _ => [],
    };

    internal static IEnumerable<CoreExpression> Statements(IReadOnlyList<CoreStatement> statements)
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
                case CoreYield item:
                    yield return item.Value;
                    break;
                case CoreSequenceLoop loop:
                    yield return loop.Source;
                    foreach (CoreExpression inner in Statements([.. loop.Before, .. loop.Body]))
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

    private static string SearchNote(string function, IEnumerable<string> tried, int count)
    {
        const int shown = 5;
        string inputs = string.Join(", ", tried.Take(shown).Select(static tuple => "(" + tuple + ")"));
        string more = count > shown ? " (" + (count - shown).ToString("N0", CultureInfo.InvariantCulture) + " more)" : string.Empty;
        return "a search also ran " + function + " with " + inputs + more + " and did not confirm a break";
    }
}
