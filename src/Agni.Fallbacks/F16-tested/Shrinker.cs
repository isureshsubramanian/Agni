using Agni.Core;

namespace Agni.Fallbacks;

internal sealed class Shrinker(CoreProgram program, RealErrors? errors = null)
{
    private const int SimplestDepth = 12;

    public IEnumerable<Generated> Candidates(Generated value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Type?.Kind switch
        {
            CoreTypeKind.IntType => IntCandidates((long)value.Value!),
            CoreTypeKind.FloatType => FloatCandidates((double)value.Value!),
            CoreTypeKind.Bool => (bool)value.Value! ? [ValueMaker.OfBool(false)] : [],
            CoreTypeKind.Byte => ByteCandidates((byte)value.Value!),
            CoreTypeKind.Text => TextCandidates((string)value.Value!),
            CoreTypeKind.List or CoreTypeKind.Set => ItemCandidates(value),
            CoreTypeKind.Map => MapCandidates(value),
            CoreTypeKind.Record or CoreTypeKind.Choice => DataCandidates(value),
            _ => [],
        };
    }

    private static IEnumerable<Generated> IntCandidates(long value)
    {
        if (value == 0)
        {
            yield break;
        }

        var seen = new HashSet<long> { value };
        if (seen.Add(0))
        {
            yield return ValueMaker.OfInt(0);
        }

        for (long step = value / 2; step != 0; step /= 2)
        {
            long next = value - step;
            if (seen.Add(next))
            {
                yield return ValueMaker.OfInt(next);
            }
        }

        if (seen.Add(value - Math.Sign(value)))
        {
            yield return ValueMaker.OfInt(value - Math.Sign(value));
        }
    }

    private static IEnumerable<Generated> FloatCandidates(double value)
    {
        if (BitConverter.DoubleToInt64Bits(value) == 0)
        {
            yield break;
        }

        var seen = new HashSet<long> { BitConverter.DoubleToInt64Bits(value) };
        double[] steps = double.IsFinite(value)
            ? [0.0, Math.Truncate(value), Math.Round(value / 2, 3)]
            : [0.0];
        foreach (double next in steps)
        {
            if (seen.Add(BitConverter.DoubleToInt64Bits(next)))
            {
                yield return ValueMaker.OfFloat(next);
            }
        }
    }

    private static IEnumerable<Generated> ByteCandidates(byte value)
    {
        if (value == 0)
        {
            yield break;
        }

        var seen = new HashSet<byte> { value };
        foreach (byte next in new byte[] { 0, (byte)(value / 2), (byte)(value - 1) })
        {
            if (seen.Add(next))
            {
                yield return ValueMaker.OfByte(next);
            }
        }
    }

    private static IEnumerable<Generated> TextCandidates(string value)
    {
        if (value.Length == 0)
        {
            yield break;
        }

        string[] runes = [.. value.EnumerateRunes().Select(static r => r.ToString())];
        var seen = new HashSet<string>(StringComparer.Ordinal) { value };
        foreach (string next in TextShrinks(runes))
        {
            if (seen.Add(next))
            {
                yield return ValueMaker.OfText(next);
            }
        }
    }

    private const int MostDetailedShrinkLength = 4096;

    private static IEnumerable<int> EndCuts(int count)
    {
        int last = 0;
        for (int cut = count / 4; cut >= 1; cut /= 2)
        {
            if (cut != last)
            {
                last = cut;
                yield return cut;
            }
        }

        if (last != 1)
        {
            yield return 1;
        }
    }

    private static IEnumerable<string> TextShrinks(string[] runes)
    {
        yield return string.Empty;
        if (runes.Length > 1)
        {
            yield return string.Concat(runes.Take(runes.Length / 2));
            yield return string.Concat(runes.Skip(runes.Length / 2));
        }

        if (runes.Length > MostDetailedShrinkLength)
        {
            foreach (int cut in EndCuts(runes.Length))
            {
                yield return string.Concat(runes.Take(runes.Length - cut));
            }

            yield break;
        }

        if (runes.Length > 1)
        {
            for (int i = 0; i < runes.Length; i++)
            {
                yield return string.Concat(runes.Where((_, j) => j != i));
            }
        }

        for (int i = 0; i < runes.Length; i++)
        {
            if (!string.Equals(runes[i], "a", StringComparison.Ordinal))
            {
                yield return string.Concat(runes.Select((r, j) => j == i ? "a" : r));
            }
        }
    }

    private IEnumerable<Generated> ItemCandidates(Generated value)
    {
        IReadOnlyList<Generated> items = value.Parts;
        if (items.Count == 0)
        {
            yield break;
        }

        CoreType type = value.Type!;
        Generated Make(IReadOnlyList<Generated> parts) =>
            type.Kind == CoreTypeKind.Set ? ValueMaker.OfSet(type, parts) : ValueMaker.OfList(type, parts);

        yield return Make([]);
        if (items.Count > 1)
        {
            yield return Make([.. items.Take(items.Count / 2)]);
            yield return Make([.. items.Skip(items.Count / 2)]);
            if (items.Count > MostDetailedShrinkLength)
            {
                foreach (int cut in EndCuts(items.Count))
                {
                    yield return Make([.. items.Take(items.Count - cut)]);
                }

                yield break;
            }

            for (int i = 0; i < items.Count; i++)
            {
                yield return Make([.. items.Where((_, j) => j != i)]);
            }
        }

        for (int i = 0; i < items.Count; i++)
        {
            foreach (Generated smaller in Candidates(items[i]))
            {
                yield return Make([.. items.Select((x, j) => j == i ? smaller : x)]);
            }
        }
    }

    private IEnumerable<Generated> MapCandidates(Generated value)
    {
        IReadOnlyList<Generated> parts = value.Parts;
        if (parts.Count == 0)
        {
            yield break;
        }

        CoreType type = value.Type!;
        yield return ValueMaker.OfMap(type, []);
        int pairs = parts.Count / 2;
        if (pairs > 1)
        {
            int midpoint = (pairs / 2) * 2;
            yield return ValueMaker.OfMap(type, [.. parts.Take(midpoint)]);
            if (pairs > MostDetailedShrinkLength)
            {
                yield return ValueMaker.OfMap(type, [.. parts.Skip(midpoint)]);
                foreach (int cut in EndCuts(pairs))
                {
                    yield return ValueMaker.OfMap(type, [.. parts.Take(parts.Count - (cut * 2))]);
                }

                yield break;
            }

            for (int i = 0; i < pairs; i++)
            {
                yield return ValueMaker.OfMap(type, [.. parts.Where((_, j) => j / 2 != i)]);
            }
        }

        for (int i = 0; i < parts.Count; i++)
        {
            foreach (Generated smaller in Candidates(parts[i]))
            {
                yield return ValueMaker.OfMap(type, [.. parts.Select((x, j) => j == i ? smaller : x)]);
            }
        }
    }

    private IEnumerable<Generated> DataCandidates(Generated value)
    {
        CoreDataType? data = value.Data;
        CoreCase? current = value.Case;
        if (data is null || current is null)
        {
            yield break;
        }

        if (RealErrors.IsOne(value))
        {
            foreach (Generated smaller in errors?.Smaller(value) ?? [])
            {
                yield return smaller;
            }

            yield break;
        }

        CoreType type = value.Type!;
        foreach (CoreCase other in data.Cases.Where(c => !JsonNeeds.Of(program).NeedsError(c)).Where(c => c.Fields.Count < current.Fields.Count).OrderBy(static c => c.Fields.Count))
        {
            if (Simplest(other, data, 0) is { } simple)
            {
                yield return ValueMaker.OfData(type, data, other, simple);
            }
        }

        for (int i = 0; i < value.Parts.Count; i++)
        {
            foreach (Generated smaller in Candidates(value.Parts[i]))
            {
                Generated[] fields = [.. value.Parts.Select((x, j) => j == i ? smaller : x)];
                yield return ValueMaker.OfData(type, data, current, fields);
            }
        }
    }

    private Generated[]? Simplest(CoreCase made, CoreDataType data, int depth)
    {
        if (depth > SimplestDepth)
        {
            return null;
        }

        var fields = new List<Generated>();
        foreach (CoreField field in made.Fields)
        {
            Generated? one = SimplestOf(field.Type, depth + 1);
            if (one is null)
            {
                return null;
            }

            fields.Add(one);
        }

        return [.. fields];
    }

    private Generated? SimplestOf(CoreType type, int depth)
    {
        switch (type.Kind)
        {
            case CoreTypeKind.IntType:
                return ValueMaker.OfInt(0);
            case CoreTypeKind.FloatType:
                return ValueMaker.OfFloat(0.0);
            case CoreTypeKind.Bool:
                return ValueMaker.OfBool(false);
            case CoreTypeKind.Byte:
                return ValueMaker.OfByte(0);
            case CoreTypeKind.Text:
                return ValueMaker.OfText(string.Empty);
            case CoreTypeKind.List:
                return ValueMaker.OfList(type, []);
            case CoreTypeKind.Set:
                return ValueMaker.OfSet(type, []);
            case CoreTypeKind.Map:
                return ValueMaker.OfMap(type, []);
            case CoreTypeKind.Record or CoreTypeKind.Choice:
                CoreDataType? data = program.FindDataType(type.Name);
                if (data is null || data.Cases.Count == 0 || depth > SimplestDepth)
                {
                    return null;
                }

                foreach (CoreCase made in data.Cases.Where(c => data.Origin != CoreDataOrigin.Json && !JsonNeeds.Of(program).NeedsError(c)).OrderBy(static c => c.Fields.Count))
                {
                    if (Simplest(made, data, depth) is { } fields)
                    {
                        return ValueMaker.OfData(type, data, made, fields);
                    }
                }

                return null;
            default:
                return null;
        }
    }
}
