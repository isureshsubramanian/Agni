using System.Runtime.CompilerServices;
using Agni.Diagnostics;

namespace Agni.Semantics;

public static class BuiltIns
{
    public const string SeqName = "Seq";

    public const string ToListName = "to_list";

    private static readonly ConditionalWeakTable<AgniType, AgniType> Sequences = new();
    private static readonly ConditionalWeakTable<AgniType, FunctionSymbol> ToLists = new();

    public static AgniType SequenceOf(AgniType item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.IsError || item.Kind == TypeKind.Nothing
            ? AgniType.Error
            : Sequences.GetValue(item, static element => AgniType.ForBuiltIn(TypeKind.Seq, $"{SeqName}<{element}>", element, null));
    }

    public static FunctionSymbol Print { get; } = new(
        "print",
        [new ParameterSymbol("text", AgniType.Text, ParameterMarker.None, null, default)],
        AgniType.Nothing,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);

    public static FunctionSymbol CompareText { get; } = new(
        "compare_text",
        [
            new ParameterSymbol("a", AgniType.Text, ParameterMarker.None, null, default),
            new ParameterSymbol("b", AgniType.Text, ParameterMarker.None, null, default),
        ],
        AgniType.IntType,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);

    public static FunctionSymbol ToFloat { get; } = Method("to_float", AgniType.IntType, AgniType.FloatType);

    public static FunctionSymbol Round { get; } = Method("round", AgniType.FloatType, AgniType.IntType);

    public static FunctionSymbol Sort { get; } = DeclareSort();

    public static IReadOnlyList<FunctionSymbol> Functions { get; } = [Print, CompareText, Sort, .. NamedProperties.All, DatabaseFunctions.Open, JsonFunctions.From, JsonFunctions.To];

    private static FunctionSymbol DeclareSort()
    {
        AgniType item = AgniType.ForTypeParameter("T", 0, TypeParameterLimit.Ordered);
        AgniType list = CollectionTypes.ListOf(item);
        return new FunctionSymbol("sort", [new ParameterSymbol("xs", list, ParameterMarker.None, null, default)],
            list, isPublic: true, declaration: null, nameSpan: default, isBuiltIn: true)
        {
            TypeParameters = [item],
        };
    }

    public static FunctionSymbol ToInt { get; } = Method("to_int", AgniType.Byte, AgniType.IntType);

    public static FunctionSymbol IsNaN { get; } = Method("is_nan", AgniType.FloatType, AgniType.Bool);

    public static FunctionSymbol IsFinite { get; } = Method("is_finite", AgniType.FloatType, AgniType.Bool);

    public static IReadOnlyList<FunctionSymbol> Methods { get; } = [ToFloat, Round, ToInt, IsNaN, IsFinite];

    internal static FunctionSymbol SequenceRead { get; } = Method("sequence", AgniType.Error, AgniType.Error);

    public static FunctionSymbol Unwrap { get; } = Method("unwrap", AgniType.Error, AgniType.Error);

    public static FunctionSymbol? FindMethod(string name, AgniType receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (receiver.Kind == TypeKind.Seq && string.Equals(name, ToListName, StringComparison.Ordinal))
        {
            return ToLists.GetValue(receiver, static sequence => Method(ToListName, sequence, CollectionTypes.ListOf(sequence.Element!)));
        }

        foreach (FunctionSymbol method in Methods)
        {
            if (string.Equals(method.Name, name, StringComparison.Ordinal) && method.Parameters[0].Type == receiver)
            {
                return method;
            }
        }

        return null;
    }

    public static bool IsMethodName(string name) => Methods.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal));

    private static FunctionSymbol Method(string name, AgniType receiver, AgniType result) => new(
        name,
        [new ParameterSymbol("receiver", receiver, ParameterMarker.None, null, default(TextSpan))],
        result,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);
}
