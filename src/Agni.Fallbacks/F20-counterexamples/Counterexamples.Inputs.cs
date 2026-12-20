using System.Globalization;
using System.Numerics;
using Agni.Core;
using Agni.Obligations;
using Agni.Prover;
using Agni.Runtime;

namespace Agni.Fallbacks;

internal sealed record MadeInput(Generated? Value, string? Problem)
{
    public static MadeInput Of(Generated value) => new(value, null);

    public static MadeInput Cannot(string problem) => new(null, problem);

    public static MadeInput Unknown { get; } = new(null, null);
}

internal sealed partial class Replay
{
    private const int MostFillTries = 64;

    private const int MostFillDepth = 6;

    private const int MostRandomFills = 32;

    private const int MostSetDraws = 8;

    private const ulong FillSeed = 0x51EDA9C0FFEE0317UL;

    private static CoreRangeShape? RangeShapeOf(CoreLocal parameter) =>
        parameter.RangeShape ?? (parameter.RangeType is { } range ? new CoreRangeShape(range, []) : null);

    private async Task<MadeInput> MakeAsync(InputShape shape, CoreRangeShape? range, Candidate candidate, FillChoice choice, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (shape)
        {
            case NumberInput number:
            {
                BigInteger value = candidate.Numbers.TryGetValue(number.Name, out BigInteger found) ? found : BigInteger.Zero;
                if (number.Type.Kind == CoreTypeKind.Byte)
                {
                    return value >= byte.MinValue && value <= byte.MaxValue ? MadeInput.Of(ValueMaker.OfByte((byte)value)) : MadeInput.Unknown;
                }

                return number.Type.Kind == CoreTypeKind.IntType && value >= long.MinValue && value <= long.MaxValue
                    ? MadeInput.Of(ValueMaker.OfInt((long)value))
                    : MadeInput.Unknown;
            }

            case TruthInput truth:
                return MadeInput.Of(ValueMaker.OfBool(candidate.Truths.TryGetValue(truth.Name, out bool held) && held));
            case FloatInput number:
            {
                BigInteger pattern = candidate.Numbers.TryGetValue(number.Name, out BigInteger found) ? found : BigInteger.Zero;
                if (pattern < long.MinValue || pattern > long.MaxValue)
                {
                    return MadeInput.Unknown;
                }

                return MadeInput.Of(Decimal(BitConverter.Int64BitsToDouble((long)pattern)));
            }

            case DataInput data:
            {
                BigInteger tag = data.Tag.IsNumber ? data.Tag.Value
                    : candidate.Numbers.TryGetValue(data.Tag.Text, out BigInteger chosen) ? chosen : BigInteger.Zero;
                if (tag < 0 || tag >= data.Data.Cases.Count || tag >= data.Fields.Count)
                {
                    return MadeInput.Unknown;
                }

                int index = (int)tag;
                CoreCase made = data.Data.Cases[index];
                var fields = new List<Generated>();
                for (int i = 0; i < data.Fields[index].Count; i++)
                {
                    CoreRangeShape? fieldShape = i < made.Fields.Count ? ValueMaker.ShapeOf(data.Data, made, i, range) : null;
                    MadeInput field = await MakeAsync(data.Fields[index][i], fieldShape, candidate, choice, cancellationToken).ConfigureAwait(false);
                    if (field.Value is not { } value)
                    {
                        return field;
                    }

                    if (!choice.KeepRuleBreaks && fieldShape is not null && data.Type.Kind == CoreTypeKind.Record && data.Fields[index][i] is NumberInput
                        && !await MeetsAsync(value, fieldShape, cancellationToken).ConfigureAwait(false))
                    {
                        choice.Used = true;
                        choice.RuleSwapped = true;
                        if (await FillAsync(data.Fields[index][i].Type, fieldShape, 0, choice, cancellationToken).ConfigureAwait(false) is not { } filled)
                        {
                            return MadeInput.Unknown;
                        }

                        value = filled;
                    }

                    fields.Add(value);
                }

                return MadeInput.Of(data.Data.IsKeeper ? ValueMaker.OfKeeper(data.Type, made, fields) : ValueMaker.OfData(data.Type, data.Data, made, [.. fields]));
            }

            case ListInput list:
            {
                (IReadOnlyList<Generated>? items, string? problem) = await ItemsAsync(list, range?.Argument(0), candidate, distinct: false, choice, cancellationToken).ConfigureAwait(false);
                return items is null ? MadeInput.Cannot(problem ?? "the list could not be built") : MadeInput.Of(ValueMaker.OfList(list.Type, items));
            }

            case SetInput set:
            {
                (IReadOnlyList<Generated>? items, string? problem) = await ItemsAsync(set.Items, range?.Argument(0), candidate, distinct: true, choice, cancellationToken).ConfigureAwait(false);
                return items is null ? MadeInput.Cannot(problem ?? "the set could not be built") : MadeInput.Of(ValueMaker.OfSet(set.Type, items));
            }

            case TextInput text:
                return await MakeTextAsync(text, range, candidate, choice, cancellationToken).ConfigureAwait(false);

            case LimitedInput { Type.LimitExample.Kind: CoreTypeKind.IntType }:
                return MadeInput.Of(ValueMaker.OfInt(SearchValues.Integers[choice.Variant % SearchValues.Integers.Count]));

            case LimitedInput:
            case OtherInput { Type.Kind: CoreTypeKind.Record or CoreTypeKind.Map }:
                choice.Used = true;
                return await FillAsync(shape.Type, range, 0, choice, cancellationToken).ConfigureAwait(false) is { } filledValue
                    ? MadeInput.Of(filledValue) : MadeInput.Unknown;

            default:
                return MadeInput.Unknown;
        }
    }

    private async Task<MadeInput> MakeTextAsync(TextInput text, CoreRangeShape? range, Candidate candidate, FillChoice choice, CancellationToken cancellationToken)
    {
        choice.Used = true;
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        string? selected = null;
        foreach (TextEquality equality in text.Equalities)
        {
            if (candidate.Truths.TryGetValue(equality.Fact, out bool same))
            {
                if (same)
                {
                    if (selected is not null && !string.Equals(selected, equality.Literal, StringComparison.Ordinal))
                    {
                        return MadeInput.Unknown;
                    }

                    selected = equality.Literal;
                }
                else
                {
                    excluded.Add(equality.Literal);
                }
            }
        }

        if (selected is not null)
        {
            Generated value = ValueMaker.OfText(selected);
            return !excluded.Contains(selected) && await MeetsAsync(value, range, cancellationToken).ConfigureAwait(false)
                ? MadeInput.Of(value) : MadeInput.Unknown;
        }

        if (text.Code is { } code && candidate.CodePoints(code, Counterexamples.MostListItems) is { } points
            && SearchValues.TextOf(points) is { } built && !excluded.Contains(built))
        {
            Generated value = ValueMaker.OfText(built);
            if (await MeetsAsync(value, range, cancellationToken).ConfigureAwait(false))
            {
                return MadeInput.Of(value);
            }
        }

        if (await FillAsync(CoreType.Text, range, 0, choice, cancellationToken).ConfigureAwait(false) is { Value: string filled } preferred
            && !excluded.Contains(filled))
        {
            return MadeInput.Of(preferred);
        }

        for (int k = 0; k < MostFillTries; k++)
        {
            string word = LetterWord(k);
            if (!excluded.Contains(word))
            {
                Generated value = ValueMaker.OfText(word);
                if (await MeetsAsync(value, range, cancellationToken).ConfigureAwait(false))
                {
                    return MadeInput.Of(value);
                }
            }
        }

        return MadeInput.Unknown;
    }

    private async Task<(IReadOnlyList<Generated>? Items, string? Problem)> ItemsAsync(
        ListInput list, CoreRangeShape? itemShape, Candidate candidate, bool distinct, FillChoice choice, CancellationToken cancellationToken)
    {
        string what = distinct ? "set" : "list";
        BigInteger count = candidate.Evaluate(list.Length) ?? BigInteger.Zero;
        if (count < 0)
        {
            return (null, "the prover's case has a " + what + " of " + count.ToString(CultureInfo.InvariantCulture) + " items, which no " + what + " can have");
        }

        if (count > Counterexamples.MostListItems)
        {
            return (null, "the prover's case needs a " + what + " of " + count.ToString("N0", CultureInfo.InvariantCulture) + " items, and Agni builds at most "
                + Counterexamples.MostListItems.ToString("N0", CultureInfo.InvariantCulture) + " items for a case");
        }

        int length = (int)count;
        var slots = new Generated?[length];
        bool numbers = list.Element.Kind is CoreTypeKind.IntType or CoreTypeKind.Byte or CoreTypeKind.FloatType;
        if (numbers)
        {
            foreach (Term atom in candidate.Atoms.Values)
            {
                if (atom.Kind != TermKind.Apply || !string.Equals(atom.Head, InputShapes.ItemName, StringComparison.Ordinal) || atom.Args.Count != 2
                    || atom.Args[0].Kind != TermKind.Name || !string.Equals(atom.Args[0].Text, list.List.Text, StringComparison.Ordinal))
                {
                    continue;
                }

                if (candidate.Evaluate(atom.Args[1]) is not { } at || at < 0 || at >= length || !candidate.Numbers.TryGetValue(atom.Text, out BigInteger item))
                {
                    continue;
                }

                Generated? made = list.Element.Kind switch
                {
                    CoreTypeKind.Byte => item >= byte.MinValue && item <= byte.MaxValue ? ValueMaker.OfByte((byte)item) : null,
                    CoreTypeKind.FloatType => item >= long.MinValue && item <= long.MaxValue ? Decimal(BitConverter.Int64BitsToDouble((long)item)) : null,
                    _ => item >= long.MinValue && item <= long.MaxValue ? ValueMaker.OfInt((long)item) : null,
                };
                if (made is null)
                {
                    return (null, "the prover's case needs item " + at.ToString(CultureInfo.InvariantCulture) + " of the " + what + " to be " + item.ToString(CultureInfo.InvariantCulture)
                        + ", which is outside " + list.Element.Name);
                }

                if (slots[(int)at] is { } known && !string.Equals(known.Text, made.Text, StringComparison.Ordinal))
                {
                    return (null, "the prover's case gives item " + at.ToString(CultureInfo.InvariantCulture) + " of the " + what + " two different values");
                }

                slots[(int)at] = made;
            }
        }

        var used = new HashSet<string>(slots.Where(static s => s is not null).Select(static s => s!.Text), StringComparer.Ordinal);
        if (distinct && used.Count != slots.Count(static s => s is not null))
        {
            return (null, "the prover's case needs a set with two equal items");
        }

        if (!distinct)
        {
            if (slots.Any(static s => s is null))
            {
                choice.Used = true;
                if (choice.Seeded)
                {
                    for (int i = 0; i < slots.Length; i++)
                    {
                        if (slots[i] is not null)
                        {
                            continue;
                        }

                        slots[i] = await FillAsync(list.Element, itemShape, 0, choice, cancellationToken).ConfigureAwait(false);
                        if (slots[i] is null)
                        {
                            return (null, "it cannot yet build items of type " + list.Element.Name + " to fill the " + what + " with");
                        }
                    }
                }
                else
                {
                    if (await FillAsync(list.Element, itemShape, 0, choice, cancellationToken).ConfigureAwait(false) is not { } filler)
                    {
                        return (null, "it cannot yet build items of type " + list.Element.Name + " to fill the " + what + " with");
                    }

                    for (int i = 0; i < slots.Length; i++)
                    {
                        slots[i] ??= filler;
                    }
                }
            }

            return ([.. slots.Select(static s => s!)], null);
        }

        choice.Used |= slots.Any(static s => s is null);
        int next = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] is not null)
            {
                continue;
            }

            Generated? found = null;
            for (int attempt = 0; choice.Variant > 0 && found is null && attempt < (choice.Seeded ? MostSetDraws : 1); attempt++)
            {
                Generated? preferred = await FillAsync(list.Element, itemShape, 0, choice, cancellationToken).ConfigureAwait(false);
                if (preferred is not null && !used.Contains(preferred.Text))
                {
                    found = preferred;
                }
            }

            while (found is null && next < length + used.Count + MostFillTries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Generated? tried = Nth(list.Element, next++);
                if (tried is null)
                {
                    break;
                }

                if (!used.Contains(tried.Text) && await MeetsAsync(tried, itemShape, cancellationToken).ConfigureAwait(false))
                {
                    found = tried;
                }
            }

            if (found is null)
            {
                return (null, "it cannot yet build " + length.ToString(CultureInfo.InvariantCulture) + " different items of type " + list.Element.Name + " for the set");
            }

            used.Add(found.Text);
            slots[i] = found;
        }

        return ([.. slots.Select(static s => s!)], null);
    }

    private async Task<bool> MeetsAsync(Generated value, CoreRangeShape? shape, CancellationToken cancellationToken)
    {
        var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget };
        return await BreaksRangeAsync(value.Value, shape, "a filled item", 0, limits, cancellationToken).ConfigureAwait(false) is null;
    }

    private async Task<Generated?> FillAsync(CoreType type, CoreRangeShape? shape, int depth, FillChoice choice, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (depth > MostFillDepth)
        {
            return null;
        }

        if (choice.Variant > 0 && await VariedAsync(type, shape, depth, choice, cancellationToken).ConfigureAwait(false) is { } varied)
        {
            return varied;
        }

        FillChoice plain = choice.Plain;
        if (type.Kind is CoreTypeKind.Record or CoreTypeKind.Choice)
        {
            if (await FillDataAsync(type, shape, depth, plain, cancellationToken).ConfigureAwait(false) is { } data)
            {
                return data;
            }
        }
        else
        {
            for (int k = 0; k < MostFillTries; k++)
            {
                if (Nth(type, k) is not { } value)
                {
                    break;
                }

                if (await MeetsAsync(value, shape, cancellationToken).ConfigureAwait(false))
                {
                    return value;
                }
            }
        }

        return await RandomFillAsync(type, shape, plain, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Generated?> FillDataAsync(CoreType type, CoreRangeShape? shape, int depth, FillChoice choice, CancellationToken cancellationToken)
    {
        if (program.FindDataType(type.Name) is not { } data)
        {
            return null;
        }

        IEnumerable<CoreCase> ordered = [.. data.Cases.OrderBy(static c => c.Fields.Count)];
        int turn = choice.Variant > 0 && data.Cases.Count > 1 ? (choice.Variant - 1) % data.Cases.Count : 0;
        ordered = ordered.Skip(turn).Concat(ordered.Take(turn));
        foreach (CoreCase made in ordered)
        {
            var fields = new List<Generated>();
            for (int i = 0; i < made.Fields.Count; i++)
            {
                if (await FillAsync(made.Fields[i].Type, ValueMaker.ShapeOf(data, made, i, shape), depth + 1, choice, cancellationToken).ConfigureAwait(false) is not { } field)
                {
                    break;
                }

                fields.Add(field);
            }

            if (fields.Count != made.Fields.Count)
            {
                continue;
            }

            Generated value = ValueMaker.OfData(type, data, made, [.. fields]);
            if (await MeetsAsync(value, shape, cancellationToken).ConfigureAwait(false))
            {
                return value;
            }
        }

        return null;
    }

    private async Task<Generated?> RandomFillAsync(CoreType type, CoreRangeShape? shape, FillChoice choice, CancellationToken cancellationToken)
    {
        if (ValueMaker.Unsupported(type, program) is not null)
        {
            return null;
        }

        ValueMaker maker = choice.Variant == 0 && type.Kind is not (CoreTypeKind.Interface or CoreTypeKind.TypeParameter)
            ? new ValueMaker(program, new SplitMix(FillSeed))
            : choice.Maker ??= new ValueMaker(program, new SplitMix(FillSeed + (ulong)choice.Variant));
        for (int i = 0; i < MostRandomFills; i++)
        {
            Generated value;
            try
            {
                value = maker.Make(type, type.Kind == CoreTypeKind.Map ? 6 : 3, shape);
            }
            catch (CannotGenerateException)
            {
                return null;
            }

            if (await MeetsAsync(value, shape, cancellationToken).ConfigureAwait(false))
            {
                return value;
            }
        }

        return null;
    }

    private static Generated? Nth(CoreType type, int k) => type.Kind switch
    {
        CoreTypeKind.IntType => ValueMaker.OfInt(k == 0 ? 0 : (k % 2 == 1 ? (k + 1) / 2 : -(k / 2))),
        CoreTypeKind.Byte => k < 256 ? ValueMaker.OfByte((byte)k) : null,
        CoreTypeKind.Bool => k < 2 ? ValueMaker.OfBool(k == 1) : null,
        CoreTypeKind.FloatType => ValueMaker.OfFloat(k == 0 ? 0.0 : (k % 2 == 1 ? (k + 1) / 2 : -(k / 2))),
        CoreTypeKind.Text => ValueMaker.OfText(LetterWord(k)),
        CoreTypeKind.List => k == 0 ? ValueMaker.OfList(type, []) : null,
        CoreTypeKind.Set => k == 0 ? ValueMaker.OfSet(type, []) : null,
        CoreTypeKind.Map => k == 0 ? ValueMaker.OfMap(type, []) : null,
        _ => null,
    };

    internal static Generated Decimal(double value) => new(value, AgniText.OfFloat(value)) { Source = ValueMaker.FloatText(value), Type = CoreType.FloatType };

    private static string LetterWord(int k)
    {
        if (k == 0)
        {
            return string.Empty;
        }

        var letters = new List<char>();
        for (int rest = k; rest > 0; rest = (rest - 1) / 26)
        {
            letters.Add((char)('a' + ((rest - 1) % 26)));
        }

        letters.Reverse();
        return new string([.. letters]);
    }
}
