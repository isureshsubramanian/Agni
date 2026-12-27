using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

public abstract record InputShape(CoreType Type);

public sealed record NumberInput(CoreType Type, string Name) : InputShape(Type);

public sealed record TruthInput(string Name) : InputShape(CoreType.Bool);

public sealed record TextInput(IReadOnlyList<TextEquality> Equalities) : InputShape(CoreType.Text)
{
    public string? Code { get; init; }
}

public sealed record FloatInput(string Name) : InputShape(CoreType.FloatType);

public sealed record TextEquality(string Fact, string Literal);

public sealed record DataInput(CoreType Type, CoreDataType Data, Term Tag, IReadOnlyList<IReadOnlyList<InputShape>> Fields) : InputShape(Type);

public sealed record ListInput(CoreType Type, Term List, Term Length, CoreType Element) : InputShape(Type);

public sealed record SetInput(CoreType Type, ListInput Items) : InputShape(Type);

public sealed record LimitedInput(CoreType Type) : InputShape(Type);

public sealed record OtherInput(CoreType Type) : InputShape(Type);

public sealed record ParameterInput(CoreLocal Parameter, InputShape Shape);

public sealed record CounterexampleInput(string Name, string Text)
{
    private readonly string? _source;

    public string? Binding { get; init; }

    public string Source
    {
        get => _source ?? Text;
        init => _source = value;
    }
}

public sealed record Counterexample(string Function, IReadOnlyList<CounterexampleInput> Inputs, string Stop)
{
    public string? Test { get; init; }

    public bool FixedCall { get; init; }

    public string? Called { get; init; }

    public string? Note { get; init; }

    public string? TwinBody { get; init; }

    public string? TwinStopKey { get; init; }

    public bool OnItsOwn { get; init; }

    public string CalledText => Called ?? Function + "()";

    public string Shown => string.Join(", ", Inputs.Select(static i => i.Name + " = " + i.Text));
}

public static class InputShapes
{
    public const string ItemName = Walker.ItemName;

    public static IReadOnlyList<string> Names(IReadOnlyList<ParameterInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var names = new List<string>();
        foreach (ParameterInput input in inputs)
        {
            Collect(input.Shape, names);
        }

        return names;
    }

    public static Dictionary<string, bool> ListNames(IReadOnlyList<ParameterInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var names = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (ParameterInput input in inputs)
        {
            CollectLists(input.Shape, names);
        }

        return names;
    }

    private static void CollectLists(InputShape shape, Dictionary<string, bool> names)
    {
        switch (shape)
        {
            case ListInput { List.Kind: TermKind.Name } list:
                names[list.List.Text] = list.Element.Kind == CoreTypeKind.FloatType;
                break;
            case SetInput { Items.List.Kind: TermKind.Name } set:
                names[set.Items.List.Text] = set.Items.Element.Kind == CoreTypeKind.FloatType;
                break;
            case DataInput data:
                foreach (InputShape field in data.Fields.SelectMany(static f => f))
                {
                    CollectLists(field, names);
                }

                break;
            default:
                break;
        }
    }

    public static IReadOnlyList<string> FloatNames(IReadOnlyList<ParameterInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return [.. inputs.SelectMany(input => DecimalNames(input.Shape)).Distinct(StringComparer.Ordinal)];
    }

    public static bool HasDecimal(InputShape shape) => DecimalNames(shape).Any();

    private static IEnumerable<string> DecimalNames(InputShape shape) => shape switch
    {
        FloatInput number => [number.Name],
        DataInput data => data.Fields.SelectMany(static fields => fields).SelectMany(DecimalNames),
        _ => [],
    };

    public static IEnumerable<CoreType> ConcreteTypes(CoreType type, CoreProgram program)
    {
        CoreType example = type.LimitExample ?? type;
        if (example.Kind != CoreTypeKind.Interface)
        {
            if (example.Kind != CoreTypeKind.TypeParameter)
            {
                yield return example;
            }

            yield break;
        }

        if (program.InterfaceProviders.TryGetValue(example.Name, out var providers))
        {
            foreach (CoreDataType data in program.DataTypes)
            {
                if (!data.IsChoice && data.Cases.Count == 1 && !data.Type.HoldsTypeParameter
                    && providers.Contains(data.Cases[0].Name))
                {
                    yield return data.Type;
                }
            }
        }
    }

    public static IReadOnlyList<string> TextCodes(IReadOnlyList<ParameterInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var codes = new List<string>();
        foreach (ParameterInput input in inputs)
        {
            CollectTexts(input.Shape, codes);
        }

        return [.. codes.Distinct(StringComparer.Ordinal)];
    }

    private static void CollectTexts(InputShape shape, List<string> codes)
    {
        switch (shape)
        {
            case TextInput { Code: { } code }:
                codes.Add(code);
                break;
            case DataInput data:
                foreach (InputShape field in data.Fields.SelectMany(static f => f))
                {
                    CollectTexts(field, codes);
                }

                break;
            default:
                break;
        }
    }

    private static void Collect(InputShape shape, List<string> names)
    {
        switch (shape)
        {
            case NumberInput number:
                names.Add(number.Name);
                break;
            case DataInput data:
                if (data.Tag.Kind == TermKind.Name)
                {
                    names.Add(data.Tag.Text);
                }

                foreach (InputShape field in data.Fields.SelectMany(static f => f))
                {
                    Collect(field, names);
                }

                break;
            default:
                break;
        }
    }

    internal static InputShape Of(Sym value, CoreType type) => value switch
    {
        IntSym { Term.Kind: TermKind.Name } number => new NumberInput(type, number.Term.Text),
        BoolSym { Formula.Kind: Prover.FormulaKind.Name } truth => new TruthInput(truth.Formula.Head),
        OpaqueSym { Type.Kind: CoreTypeKind.Text } text => new TextInput(text.InputEqualities ??= []),
        TextSym text => new TextInput(text.InputEqualities ??= []) { Code = text.Code.Kind == TermKind.Name ? text.Code.Text : null },
        FloatSym { Pattern.Kind: TermKind.Name } number => new FloatInput(number.Pattern.Text),
        DataSym data => new DataInput(
            type,
            data.Type,
            data.Tag,
            [.. data.Fields.Select((fields, c) => (IReadOnlyList<InputShape>)[.. fields.Select((f, i) => Of(f, data.Type.Cases[c].Fields[i].Type))])]),
        ListSym list => ListOf(list, type),
        SetSym set => new SetInput(type, ListOf(set.Items, CoreType.ListOf(set.Items.Element))),
        KeeperSym { Entry: { } entry } keeper when entry.Count == keeper.Fields.Count => new DataInput(
            type,
            keeper.Data,
            Term.Number(0),
            [[.. entry.Select((f, i) => Of(f, keeper.Fields[i].Type))]]),
        _ when type.Kind == CoreTypeKind.Interface || type.LimitExample is not null => new LimitedInput(type),
        _ => new OtherInput(type),
    };

    private static ListInput ListOf(ListSym list, CoreType type) => new(type, list.List, list.Length, list.Element);
}
