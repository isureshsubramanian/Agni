using System.Collections.Immutable;
using Agni.Core;
using Agni.Obligations;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Fallbacks;

internal sealed record Generated(object? Value, string Text)
{
    private readonly string? _source;

    public string Source
    {
        get => _source ?? Text;
        init => _source = value;
    }

    public CoreType? Type { get; init; }

    public IReadOnlyList<Generated> Parts { get; init; } = [];

    public CoreDataType? Data { get; init; }

    public CoreCase? Case { get; init; }

    public string? Binding { get; init; }
}

internal sealed class CannotGenerateException(string reason) : Exception(reason);

internal sealed class ValueMaker(CoreProgram program, SplitMix random)
{
    internal const string SequenceInputReason = "cannot generate a sequence input";

    private const int DeepestPlain = 3;
    private const int DeepestAtAll = 12;

    private const int MostDigits = 18;

    private const int CollectionMemberAttempts = 8;

    private const int Unreachable = int.MaxValue;

    private static readonly long[] IntEdges =
        [0, 1, -1, 2, -2, 10, -10, 100, -100, 1000, -1000, int.MaxValue, int.MinValue, long.MaxValue, long.MinValue, long.MaxValue - 1, long.MinValue + 1];

    private readonly Dictionary<CoreType, CoreType> _typeArguments = [];

    private readonly Dictionary<string, int> _nextProvider = new(StringComparer.Ordinal);

    private readonly Dictionary<string, int> _heights = new(StringComparer.Ordinal);

    private int? _length;

    private static readonly double[] FloatEdges =
        [0.0, -0.0, 1.0, -1.0, 0.5, -0.5, double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue, -double.MaxValue, double.Epsilon];

    private static readonly byte[] ByteEdges = [0, 1, 127, 128, 254, 255];

    private static readonly string[] Letters =
        ["a", "b", "c", "x", "y", "z", "A", "B", "Z", "0", "1", "9", " ", "_", "-", ".", "\"", "\\", "{", "}", "\n", "\t", "é", "€", "😀"];

    private const int MostParts = 300;

    private Generated[] _errorOrder = [];

    private int _nextError;

    private int _parts;

    public RealErrors? Errors { get; init; }

    private bool Goes(int depth) => Errors is not null && _parts < MostParts && depth < DeepestAtAll - 1;

    public static string? Unsupported(CoreType type, CoreProgram program, bool withErrors = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Unsupported(type, program, new HashSet<string>(StringComparer.Ordinal), withErrors);
    }

    private static string? Unsupported(CoreType type, CoreProgram program, HashSet<string> seen, bool withErrors)
    {
        switch (type.Kind)
        {
            case CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Bool or CoreTypeKind.Text or CoreTypeKind.Byte or CoreTypeKind.Nothing:
                return null;
            case CoreTypeKind.Seq:
                return SequenceInputReason;
            case CoreTypeKind.Interface:
            case CoreTypeKind.TypeParameter when type.LimitExample is not null:
                if (!seen.Add(type.Name))
                {
                    return null;
                }

                return Choices(type, program, seen, withErrors).Any() ? null
                    : "no record providing " + Agni.Semantics.PackageContractModule.WithoutMark((type.LimitExample ?? type).Name) + " can be generated";
            case CoreTypeKind.TypeParameter:
                return "it works for any type, and inputs for a type parameter are not generated yet";
            case CoreTypeKind.List or CoreTypeKind.Map or CoreTypeKind.Set:
                return type.Arguments.Where(a => withErrors || !JsonNeeds.Of(program).NeedsError(a)).Select(a => Unsupported(a, program, seen, withErrors)).FirstOrDefault(r => r is not null);
            case CoreTypeKind.Record or CoreTypeKind.Choice:
                if (!seen.Add(type.Name))
                {
                    return null;
                }

                CoreDataType? data = program.FindDataType(type.Name);
                if (data is null)
                {
                    return "the type " + type.Name + " is not known to the generator";
                }

                if (data.Origin == CoreDataOrigin.ForeignError)
                {
                    return "a ForeignError comes only from .NET, so it is not generated";
                }

                if (IsDatabaseError(type, program))
                {
                    return "a DbError comes only from a database, so it is not generated";
                }

                if (data.Origin == CoreDataOrigin.Json)
                {
                    if (withErrors)
                    {
                        return null;
                    }

                    return "a " + type.Name + " is made only by 'from_json' and 'to_json', so it is not generated";
                }

                if (data.IsKeeper && !data.KeeperRulesKnown)
                {
                    return "the keeper " + type.Name + " is declared in another file, so its invariant cannot be checked on generated values";
                }

                if (!withErrors && JsonNeeds.Of(program).NeedsError(type))
                {
                    return "every value of " + type.Name + " holds a JsonError, which is made only by 'from_json' and 'to_json', so it is not generated";
                }

                return data.Cases.Where(c => withErrors || !JsonNeeds.Of(program).NeedsError(c)).SelectMany(c => c.Fields).Select(f => Unsupported(f.Type, program, seen, withErrors)).FirstOrDefault(r => r is not null);
            case CoreTypeKind.Database:
                return "a Database comes only from open_database(), so it is not generated";
            default:
                return "the type " + type.Name + " is not generated yet";
        }
    }

    internal static bool IsDatabaseError(CoreType type, CoreProgram program) =>
        type.IsData && string.Equals(type.Name, Semantics.DatabaseTypes.ErrorName, StringComparison.Ordinal)
        && program.FindDataType(type.Name) is { Span.Length: 0 };

    private static IEnumerable<CoreType> Choices(CoreType type, CoreProgram program, HashSet<string> seen, bool withErrors) =>
        InputShapes.ConcreteTypes(type, program).Where(candidate =>
            Unsupported(candidate, program, new HashSet<string>(seen, StringComparer.Ordinal), withErrors) is null);

    internal static IEnumerable<CoreType> Choices(CoreType type, CoreProgram program, bool withErrors = false) =>
        Choices(type, program, new HashSet<string>(StringComparer.Ordinal), withErrors);

    public void StartInputs()
    {
        _typeArguments.Clear();
        _parts = 0;
    }

    private CoreType ChooseType(CoreType type, int depth)
    {
        if (type.Kind == CoreTypeKind.TypeParameter && _typeArguments.TryGetValue(type, out CoreType? bound))
        {
            return bound;
        }

        CoreType[] choices = [.. Choices(type, program, Errors is not null).Where(candidate => FieldHeight(candidate) < Unreachable)];
        if (Errors is not null && !Goes(depth) && choices.Length > 0)
        {
            int lowest = choices.Min(FieldHeight);
            choices = [.. choices.Where(candidate => FieldHeight(candidate) == lowest)];
        }
        if (depth >= DeepestPlain)
        {
            choices = [.. choices.Where(candidate => FieldHeight(candidate) <= DeepestAtAll - depth + (Errors is null ? 1 : -1))];
        }

        if (choices.Length == 0)
        {
            throw new CannotGenerateException("no finite input of type " + type.Name + " could be made");
        }

        int next = _nextProvider.GetValueOrDefault(type.Name) % choices.Length;
        _nextProvider[type.Name] = next + 1;
        CoreType chosen = choices[next];
        if (type.Kind == CoreTypeKind.TypeParameter)
        {
            _typeArguments.Add(type, chosen);
        }

        return chosen;
    }

    internal static bool HasExamples(CoreFunction function) =>
        function.TypeParameters.All(static parameter => parameter.LimitExample is not null);

    internal static bool ConsistentTypes(CoreFunction function, IReadOnlyList<Generated> inputs)
    {
        if (function.TypeParameters.Count == 0)
        {
            return true;
        }

        var types = new Dictionary<CoreType, CoreType>();
        return function.Parameters.Select((parameter, i) => Fits(parameter.Type, inputs[i])).All(static fits => fits);

        bool Fits(CoreType type, Generated input)
        {
            if (type.Kind == CoreTypeKind.TypeParameter)
            {
                if (input.Type is not { } actual)
                {
                    return false;
                }

                return types.TryAdd(type, actual) || types[type] == actual;
            }

            if (type.IsComposite)
            {
                return input.Parts.Select((part, i) => Fits(type.Arguments[i % type.Arguments.Count], part)).All(static fits => fits);
            }

            return input.Case is not { } dataCase || input.Parts.Select((part, i) => Fits(dataCase.Fields[i].Type, part)).All(static fits => fits);
        }
    }

    public Generated Make(CoreType type, int size) => Make(type, size, 0);

    public Generated Make(CoreType type, int size, string? rangeName) => MakeRange(type, size, 0, rangeName is null ? null : new CoreRangeShape(rangeName, []));

    public Generated Make(CoreType type, int size, CoreRangeShape? shape) => MakeRange(type, size, 0, shape);

    internal Task<Generated[]> MakeInputsAsync(CoreFunction function, int size, RangeInputs.CollectionBudget? budget, IReadOnlyList<int?>? lengths, CancellationToken cancellationToken)
    {
        StartInputs();
        Generated[] MakeInputs(Func<string, object, bool>? fits) =>
            [.. function.Parameters.Select((p, i) => MakeTop(p.Type, size,
                p.RangeShape ?? (p.RangeType is { } name ? new CoreRangeShape(name, []) : null), lengths?[i], fits))];

        if (budget is null)
        {
            return Task.FromResult(MakeInputs(null));
        }

        return CoreInterpreter.ScreenAsync(program, call => MakeInputs((name, value) =>
        {
            for (string? current = name; current is not null;)
            {
                if (!budget.CanCheck())
                {
                    return false;
                }

                CoreRangeType range = program.RangeTypes.First(r => string.Equals(r.Name, current, StringComparison.Ordinal));
                CoreRunResult check = call(range.Helper, [value], budget.Remaining);
                budget.Charge(check);
                if (check.Outcome != CoreRunOutcome.Finished || check.Value is not true)
                {
                    return false;
                }

                current = range.Parent;
            }

            return true;
        }), cancellationToken);
    }

    private Generated MakeTop(CoreType type, int size, CoreRangeShape? shape, int? length, Func<string, object, bool>? fits)
    {
        _length = length;
        try
        {
            return MakeRange(type, size, 0, shape, fits);
        }
        finally
        {
            _length = null;
        }
    }

    internal static bool IsCollection(CoreType type) => type.Kind is CoreTypeKind.List or CoreTypeKind.Set;

    internal bool HasRangeMembers(CoreFunction function)
    {
        var seen = new HashSet<(CoreType Type, CoreRangeShape? Shape)>();
        return function.Parameters.Any(p => Visit(p.Type, p.RangeShape));

        bool Visit(CoreType type, CoreRangeShape? shape)
        {
            if (type.Kind is CoreTypeKind.Interface or CoreTypeKind.TypeParameter)
            {
                return Choices(type, program, Errors is not null).Any(candidate => Visit(candidate, shape));
            }

            if (type.IsComposite)
            {
                return (type.Kind is CoreTypeKind.Map or CoreTypeKind.Set && shape?.Argument(0)?.Range is not null)
                    || type.Arguments.Where((argument, i) => Visit(argument, shape?.Argument(i))).Any();
            }

            return type.IsData && seen.Add((type, shape)) && program.FindDataType(type.Name) is { } data
                && data.Cases.Any(c => c.Fields.Where((field, i) => Visit(field.Type, ShapeOf(data, c, i, shape))).Any());
        }
    }

    internal static CoreRangeShape? ShapeOf(CoreField field) =>
        field.RangeShape ?? (field.RangeType is null ? null : new CoreRangeShape(field.RangeType, []));

    internal static CoreRangeShape? ShapeOf(CoreDataType data, CoreCase made, int field, CoreRangeShape? outer) =>
        data.Origin switch
        {
            CoreDataOrigin.Option when outer is not null => outer.Argument(0),
            CoreDataOrigin.Result when outer is not null => outer.Argument(made.Index == 0 ? 0 : 1),
            _ => ShapeOf(made.Fields[field]),
        };

    private Generated MakeRange(CoreType type, int size, int depth, CoreRangeShape? shape, Func<string, object, bool>? fits = null)
    {
        string? rangeName = shape?.Range;
        if (rangeName is not null)
        {
            size = Math.Max(size, 12);
        }

        if (rangeName is not null && (depth != 0 || _length is null) && random.OneIn(2))
        {
            CoreRangeType range = program.RangeTypes.First(r => string.Equals(r.Name, rangeName, StringComparison.Ordinal));
            CoreFunction? helper = program.FindFunction(range.Helper);
            CoreConstant[] constants = helper is null ? [] : [.. helper.Body.OfType<CoreJump>()
                .Where(static jump => jump.Value is not null)
                .SelectMany(static jump => Constants(jump.Value!))
                .Where(c => c.Type == type)];
            object[] choices = [.. constants.Select(static c => c.Value), .. type.Kind == CoreTypeKind.IntType ? WrittenNumbers.Cast<object>() : []];
            if (choices.Length > 0)
            {
                object value = choices[random.Below(choices.Length)];
                return value switch
                {
                    long number => OfInt(number),
                    double number => OfFloat(number),
                    string text => OfText(text),
                    byte number => OfByte(number),
                    _ => Make(type, size, depth, shape, fits),
                };
            }
        }

        return Make(type, size, depth, shape, fits);
    }

    internal static IEnumerable<CoreConstant> Constants(CoreExpression expression) => expression switch
    {
        CoreConstant constant => [constant],
        CorePrimitive primitive => WrittenParts(primitive).SelectMany(Constants),
        CoreChoose choice => Constants(choice.Condition).Concat(Constants(choice.WhenTrue)).Concat(Constants(choice.WhenFalse)),
        _ => [],
    };

    internal static IEnumerable<CoreExpression> WrittenParts(CorePrimitive primitive)
    {
        if (primitive.Operation is not (CoreOperation.TextSplit or CoreOperation.TextReplace))
        {
            return primitive.Arguments;
        }

        string part = primitive.Arguments[1] is CoreConstant { Value: string { Length: > 0 } written } ? written : "a";
        return primitive.Arguments.SkipLast(1).Concat(
        [
            new CoreConstant(CoreType.Text, "abc" + part + "abc", primitive.Span),
            new CoreConstant(CoreType.Text, "a" + part + "a" + part + "a", primitive.Span),
        ]);
    }

    private Generated Make(CoreType type, int size, int depth, CoreRangeShape? shape = null, Func<string, object, bool>? fits = null)
    {
        if (depth > DeepestAtAll)
        {
            throw new CannotGenerateException("its values nest without end, so no finite value of " + type.Name + " could be made");
        }

        return type.Kind switch
        {
            CoreTypeKind.Interface or CoreTypeKind.TypeParameter => Make(ChooseType(type, depth), size, depth, shape, fits),
            CoreTypeKind.IntType => Int(size),
            CoreTypeKind.FloatType => Float(size),
            CoreTypeKind.Bool => Bool(),
            CoreTypeKind.Byte => Byte(),
            CoreTypeKind.Text => Text(size, depth),
            CoreTypeKind.List => List(type, size, depth, shape, fits),
            CoreTypeKind.Map => Map(type, size, depth, shape, fits),
            CoreTypeKind.Set => Set(type, size, depth, shape, fits),
            CoreTypeKind.Record or CoreTypeKind.Choice => Data(type, size, depth, shape, fits),
            _ => throw new CannotGenerateException("the type " + type.Name + " is not generated yet"),
        };
    }

    internal IReadOnlyList<long> WrittenNumbers { get; set; } = [];

    private Generated Int(int size)
    {
        int pick = random.Below(20);
        long value = pick switch
        {
            < 3 => IntEdges[random.Below(IntEdges.Length)],
            3 => unchecked((long)random.NextBits()),
            < 10 => Digits(1 + random.Below(random.Below(MostDigits) + 1)),
            _ => random.Between(-size, size),
        };
        return OfInt(value);
    }

    private long Digits(int digits)
    {
        long most = 9;
        for (int i = 1; i < digits; i++)
        {
            most = (most * 10) + 9;
        }

        return random.Between(-most, most);
    }

    public static Generated OfInt(long value) => new(value, AgniText.OfInt(value)) { Type = CoreType.IntType };

    private Generated Float(int size)
    {
        double value = random.Below(10) < 2
            ? FloatEdges[random.Below(FloatEdges.Length)]
            : Math.Round(((random.Fraction() * 2.0) - 1.0) * size, 3);
        return OfFloat(value);
    }

    public static Generated OfFloat(double value) => new(value, FloatText(value)) { Type = CoreType.FloatType };

    internal static string FloatText(double value) =>
        double.IsNaN(value) ? "0.0 / 0.0"
        : double.IsPositiveInfinity(value) ? "1.0 / 0.0"
        : double.IsNegativeInfinity(value) ? "-1.0 / 0.0"
        : AgniText.OfFloat(value);

    private Generated Bool()
    {
        return OfBool(random.OneIn(2));
    }

    public static Generated OfBool(bool value) => new(value, AgniText.OfBool(value)) { Type = CoreType.Bool };

    private Generated Byte()
    {
        byte value = random.Below(4) == 0 ? ByteEdges[random.Below(ByteEdges.Length)] : (byte)random.Below(256);
        return OfByte(value);
    }

    public static Generated OfByte(byte value) => new(value, AgniText.OfByte(value)) { Type = CoreType.Byte };

    private Generated Text(int size, int depth)
    {
        int length = depth == 0 && _length is int exact ? exact : random.OneIn(5) ? 0 : random.Below(Math.Min(size, 8) + 1);
        string value = length <= 4096
            ? string.Concat(Enumerable.Range(0, length).Select(_ => Letters[random.Below(Letters.Length)]))
            : string.Create(length, random, static (chars, source) =>
            {
                foreach (ref char ch in chars)
                {
                    ch = Letters[source.Below(Letters.Length - 1)][0];
                }
            });
        return OfText(value);
    }

    public static Generated OfText(string value) => new(value, DataText.Quote(value)) { Type = CoreType.Text };

    private int Count(int size, int most, int depth) =>
        depth >= DeepestPlain && Goes(depth) ? random.Below(3)
            : depth >= DeepestPlain || (Errors is not null && !Goes(depth)) || random.OneIn(5) ? 0 : random.Below(Math.Min(size, most) + 1);

    private int Length(int size, int most, int depth)
    {
        if (depth == 0 && _length is { } wanted)
        {
            _length = null;
            return wanted;
        }

        return Count(size, most, depth);
    }

    private bool CanMakeItems(CoreType item, int depth) =>
        Errors is null ? !JsonNeeds.Of(program).NeedsError(item) : FieldHeight(item) < Math.Max(DeepestAtAll - depth - 1, 1);

    private Generated Error(CoreType type)
    {
        if (type.Name == Semantics.JsonTypes.ProblemName)
        {
            return Errors!.Problems[random.Below(Errors.Problems.Count)];
        }

        if (_errorOrder.Length == 0)
        {
            _errorOrder = [.. Errors!.Errors];
            for (int i = _errorOrder.Length - 1; i > 0; i--)
            {
                int j = random.Below(i + 1);
                (_errorOrder[i], _errorOrder[j]) = (_errorOrder[j], _errorOrder[i]);
            }
        }

        return _errorOrder[_nextError++ % _errorOrder.Length];
    }

    private Generated Set(CoreType type, int size, int depth, CoreRangeShape? shape, Func<string, object, bool>? fits)
    {
        int count = CanMakeItems(type.Arguments[0], depth) ? Length(size, 8, depth) : 0;
        var items = new List<Generated>(count);
        var values = new HashSet<object?>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int itemSize = Math.Max(size, count * 2);
        for (int i = 0; i < count * 4 && items.Count < count; i++)
        {
            Generated item = CollectionMember(type.Arguments[0], itemSize, depth + 1, shape?.Argument(0), fits);
            if (seen.Add(item.Source) && values.Add(item.Value))
            {
                items.Add(item);
            }
        }

        return OfSet(type, items);
    }

    private Generated List(CoreType type, int size, int depth, CoreRangeShape? shape, Func<string, object, bool>? fits)
    {
        int count = CanMakeItems(type.Arguments[0], depth) ? Length(size, 8, depth) : 0;
        var items = new List<Generated>(count);
        for (int i = 0; i < count; i++)
        {
            items.Add(MakeRange(type.Arguments[0], size, depth + 1, shape?.Argument(0), fits));
        }

        return OfList(type, items);
    }

    public static Generated OfList(CoreType type, IReadOnlyList<Generated> items) =>
        new(ImmutableList.CreateRange(items.Select(static i => i.Value)), "[" + string.Join(", ", items.Select(static i => i.Text)) + "]")
        {
            Source = "[" + string.Join(", ", items.Select(static i => i.Source)) + "]",
            Type = type,
            Parts = items,
        };

    public static Generated OfSet(CoreType type, IReadOnlyList<Generated> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var values = new HashSet<object?>();
        Generated[] distinct = [.. items.Where(item => seen.Add(item.Source) && values.Add(item.Value))];
        return new(CoreValues.SetOf([.. distinct.Select(static i => i.Value)]), "Set([" + string.Join(", ", distinct.Select(static i => i.Text)) + "])")
        {
            Source = "Set([" + string.Join(", ", distinct.Select(static i => i.Source)) + "])",
            Type = type,
            Parts = distinct,
        };
    }

    private Generated Map(CoreType type, int size, int depth, CoreRangeShape? shape, Func<string, object, bool>? fits)
    {
        bool exact = depth == 0 && _length is not null;
        int count = CanMakeItems(type.Arguments[0], depth) && CanMakeItems(type.Arguments[1], depth) ? Length(size, 6, depth) : 0;
        var parts = new List<Generated>();
        if (exact)
        {
            var keys = new HashSet<object>();
            for (int i = 0; i < count * 4 && keys.Count < count; i++)
            {
                Generated key = CollectionMember(type.Arguments[0], Math.Max(size, count * 2), depth + 1, shape?.Argument(0), fits);
                if (key.Value is { } value && keys.Add(value))
                {
                    parts.Add(key);
                    parts.Add(MakeRange(type.Arguments[1], size, depth + 1, shape?.Argument(1), fits));
                }
            }

            return OfMap(type, parts);
        }

        for (int i = 0; i < count; i++)
        {
            parts.Add(CollectionMember(type.Arguments[0], size, depth + 1, shape?.Argument(0), fits));
            parts.Add(MakeRange(type.Arguments[1], size, depth + 1, shape?.Argument(1), fits));
        }

        return OfMap(type, parts);
    }

    private Generated CollectionMember(CoreType type, int size, int depth, CoreRangeShape? shape, Func<string, object, bool>? fits)
    {
        Generated member = MakeRange(type, size, depth, shape, fits);
        if (fits is null || shape?.Range is not { } name)
        {
            return member;
        }

        for (int attempt = 1; attempt < CollectionMemberAttempts && !fits(name, member.Value!); attempt++)
        {
            member = MakeRange(type, size, depth, shape, fits);
        }

        return member;
    }

    public static Generated OfMap(CoreType type, IReadOnlyList<Generated> parts)
    {
        var entries = new List<KeyValuePair<object, object?>>();
        var texts = new List<string>();
        var sources = new List<string>();
        var kept = new List<Generated>();
        var keys = new HashSet<object>();
        for (int i = 0; i + 1 < parts.Count; i += 2)
        {
            Generated key = parts[i];
            Generated item = parts[i + 1];
            if (key.Value is null || !keys.Add(key.Value))
            {
                continue;
            }

            entries.Add(new KeyValuePair<object, object?>(key.Value, item.Value));
            texts.Add(key.Text + ": " + item.Text);
            sources.Add(key.Source + ": " + item.Source);
            kept.Add(key);
            kept.Add(item);
        }

        return new Generated(CoreValues.MapOf(entries), texts.Count == 0 ? "[:]" : "[" + string.Join(", ", texts) + "]")
        {
            Source = sources.Count == 0 ? "[:]" : "[" + string.Join(", ", sources) + "]",
            Type = type,
            Parts = kept,
        };
    }

    private Generated Data(CoreType type, int size, int depth, CoreRangeShape? shape, Func<string, object, bool>? fits)
    {
        CoreDataType data = program.FindDataType(type.Name)
            ?? throw new CannotGenerateException("the type " + type.Name + " is not known to the generator");
        if (data.Cases.Count == 0)
        {
            throw new CannotGenerateException("the choice " + type.Name + " has no cases, so no value of it exists");
        }

        _parts++;
        if (data.Origin == CoreDataOrigin.Json && Errors is not null)
        {
            return Error(type);
        }

        IReadOnlyList<CoreCase> cases = [.. data.Cases.Where(c => CaseHeight(c) != Unreachable)];
        if (cases.Count == 0)
        {
            throw new CannotGenerateException("its values nest without end, so no finite value of " + type.Name + " could be made");
        }

        if (depth >= DeepestPlain && Goes(depth) && random.OneIn(2))
        {
            int lowest = cases.Min(CaseHeight);
            cases = [.. cases.Where(c => CaseHeight(c) <= Math.Max(lowest, DeepestAtAll - depth - 1))];
        }
        else if (data.Origin == CoreDataOrigin.Option && (depth >= DeepestPlain || random.OneIn(4)))
        {
            cases = [.. cases.Where(static c => c.Fields.Count == 0)];
        }
        else if (depth >= DeepestPlain || (Errors is not null && !Goes(depth)))
        {
            int lowest = cases.Min(CaseHeight);
            cases = [.. cases.Where(c => CaseHeight(c) == lowest)];
        }

        CoreCase made = cases[random.Below(cases.Count)];
        Generated[] fields = [.. made.Fields.Select((f, i) => MakeRange(f.Type, size, depth + 1, ShapeOf(data, made, i, shape), fits))];
        return OfData(type, data, made, fields);
    }

    private int CaseHeight(CoreCase made)
    {
        int highest = 0;
        foreach (CoreField field in made.Fields)
        {
            int height = FieldHeight(field.Type);
            if (height == Unreachable)
            {
                return Unreachable;
            }

            highest = Math.Max(highest, height);
        }

        return highest + 1;
    }

    private int FieldHeight(CoreType type)
    {
        if (type.Kind == CoreTypeKind.Interface || type.LimitExample is not null)
        {
            return InputShapes.ConcreteTypes(type, program).Select(FieldHeight).DefaultIfEmpty(Unreachable).Min();
        }

        if (type.Kind is not (CoreTypeKind.Record or CoreTypeKind.Choice))
        {
            return 0;
        }

        if (!_heights.ContainsKey(type.Name))
        {
            Measure(type.Name);
        }

        return _heights.GetValueOrDefault(type.Name, Unreachable);
    }

    private void Measure(string name)
    {
        var found = new Dictionary<string, CoreDataType>(StringComparer.Ordinal);
        var waiting = new Stack<string>();
        waiting.Push(name);
        while (waiting.Count > 0)
        {
            string next = waiting.Pop();
            if (_heights.ContainsKey(next) || found.ContainsKey(next) || program.FindDataType(next) is not { } data)
            {
                continue;
            }

            found[next] = data;
            foreach (CoreField field in data.Cases.SelectMany(static c => c.Fields))
            {
                foreach (CoreType dependency in InputShapes.ConcreteTypes(field.Type, program).Where(static type => type.IsData))
                {
                    waiting.Push(dependency.Name);
                }
            }
        }

        foreach (string key in found.Keys)
        {
            _heights[key] = Unreachable;
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (CoreDataType data in found.Values)
            {
                int best = data.Origin == CoreDataOrigin.Json ? (Errors is { Errors.Count: > 0 } ? 1 : Unreachable) : data.Cases.Count == 0 ? Unreachable : data.Cases.Min(CaseHeight);
                if (best < _heights[data.Name])
                {
                    _heights[data.Name] = best;
                    changed = true;
                }
            }
        }
    }

    public static Generated OfKeeper(CoreType type, CoreCase made, IReadOnlyList<Generated> fields) =>
        new(new CoreKeeperValue(type.Name, [.. fields.Select(static f => f.Value)]),
            type.Name + "(" + string.Join(", ", made.Fields.Select((f, i) => f.Name + ": " + fields[i].Text)) + ")")
        {
            Source = type.Name + "(" + string.Join(", ", made.Fields.Select((f, i) => f.Name + ": " + fields[i].Source)) + ")",
            Type = type,
            Parts = fields,
            Case = made,
        };

    public static Generated OfData(CoreType type, CoreDataType data, CoreCase made, Generated[] fields)
    {
        if (data.IsKeeper)
        {
            return OfKeeper(type, made, fields);
        }

        var value = new CoreDataValue(type.Name, made.Name, [.. fields.Select(static f => f.Value)]);
        return new Generated(value, DataSource(data, made, [.. fields.Select(static f => f.Text)]))
        {
            Source = DataSource(data, made, [.. fields.Select(static f => f.Source)]),
            Type = type,
            Parts = fields,
            Data = data,
            Case = made,
        };
    }

    internal static string DataSource(CoreDataType data, CoreCase made, string[] fields)
    {
        if (data.Origin is CoreDataOrigin.Option or CoreDataOrigin.Result)
        {
            return made.Name + (fields.Length == 0 && string.Equals(made.Name, BuiltInTypes.None, StringComparison.Ordinal)
                ? string.Empty
                : "(" + string.Join(", ", fields) + ")");
        }

        if (fields.Length == 0)
        {
            return made.Name;
        }

        return made.Name + "(" + string.Join(", ", made.Fields.Select((f, i) => f.Name + ": " + fields[i])) + ")";
    }
}
