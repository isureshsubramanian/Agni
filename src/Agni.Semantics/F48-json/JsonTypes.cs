using Agni.Syntax;

namespace Agni.Semantics;

public sealed record JsonCall(AgniType Type, SyntaxNode Value, SyntaxNode? Most, SyntaxNode? IgnoreUnknown, bool Reads);

public static class JsonTypes
{
    public const string ErrorName = "JsonError";

    public const string ProblemName = "JsonProblem";

    public const string KindField = "kind";

    public const string ProblemsField = "problems";

    public const string PlaceField = "place";

    public const string MessageField = "message";

    public const long UsualMost = 1_000;

    public const long LargestMost = 1_000_000;

    public static bool IsPlainChoice(DataTypeSymbol data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.IsChoice && data.Cases.All(static c => c.Fields.Count == 0);
    }

    internal static IEnumerable<AgniType> MadeWhileReading(IEnumerable<JsonCall> calls, IReadOnlyCollection<AgniType> known)
    {
        var seen = new HashSet<AgniType>(ReferenceEqualityComparer.Instance);
        var made = new List<AgniType>();
        foreach (JsonCall call in calls.OrderByDescending(static c => c.Reads))
        {
            Walk(call.Type, call.Reads);
        }

        return made.Where(type => !known.Contains(type));

        void Walk(AgniType type, bool reads)
        {
            if (type.IsError || !seen.Add(type))
            {
                return;
            }

            if (reads && type.Plain.Kind is TypeKind.Record or TypeKind.Choice or TypeKind.List or TypeKind.Set or TypeKind.Map)
            {
                made.Add(BuiltInTypes.OptionOf(type));
            }

            foreach (AgniType inner in Inside(type))
            {
                if (type.Kind == TypeKind.Map)
                {
                    made.Add(BuiltInTypes.OptionOf(type.Element!));
                }

                Walk(inner, reads);
            }
        }
    }

    internal static AgniType? OpenArgument(AgniType type)
    {
        if (type.Kind == TypeKind.TypeParameter)
        {
            return type;
        }

        IEnumerable<AgniType?> parts = type.Data is { IsBuiltIn: false } data ? data.Arguments : new AgniType?[] { type.Key, type.Element, type.Failure }.Concat(type.Parameters);
        return parts.OfType<AgniType>().Select(OpenArgument).FirstOrDefault(static open => open is not null);
    }

    internal static RangeTypeSymbol? RuleInside(AgniType type)
    {
        var seen = new HashSet<AgniType>(ReferenceEqualityComparer.Instance);
        return Walk(type);

        RangeTypeSymbol? Walk(AgniType part) =>
            part.Range is { } range ? range
            : !seen.Add(part) ? null
            : Inside(part).Select(Walk).FirstOrDefault(static found => found is not null);
    }

    public static IEnumerable<AgniType> Inside(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            TypeKind.Range => [type.Base!],
            TypeKind.Map => [type.Key!, type.Element!],
            TypeKind.Option or TypeKind.List or TypeKind.Set => [type.Element!],
            TypeKind.Record or TypeKind.Choice => type.Data!.Cases.SelectMany(static c => c.Fields).Select(static f => f.Type),
            _ => [],
        };
    }
}

public static partial class BuiltInTypes
{
    public static AgniType JsonProblem { get; } = MakeJson(JsonTypes.ProblemName, (JsonTypes.PlaceField, AgniType.Text), (JsonTypes.MessageField, AgniType.Text));

    public static AgniType JsonError { get; } = MakeJson(JsonTypes.ErrorName, (JsonTypes.KindField, AgniType.Text), (JsonTypes.ProblemsField, CollectionTypes.ListOf(JsonProblem)));

    public static bool IsJson(AgniType type) => ReferenceEquals(type, JsonError) || ReferenceEquals(type, JsonProblem);

    private static AgniType MakeJson(string name, params (string Name, AgniType Type)[] fields)
    {
        AgniType type = AgniType.ForData(TypeKind.Record, name);
        var data = new DataTypeSymbol(name, type, isPublic: true, declaration: null, default);
        var made = new CaseSymbol(name, data, 0, null, default);
        for (int i = 0; i < fields.Length; i++)
        {
            made.Add(new FieldSymbol(fields[i].Name, fields[i].Type, made, i, null, default));
        }

        data.Add(made);
        return type;
    }
}

public static class JsonFunctions
{
    public const string MostLabel = "most";

    public const string IgnoreLabel = "ignore_unknown";

    public static FunctionSymbol From { get; } = Make("from_json", new ParameterSymbol("text", AgniType.Text, ParameterMarker.None, null, default), AgniType.Error);

    public static FunctionSymbol To { get; } = Make("to_json", new ParameterSymbol("value", AgniType.Error, ParameterMarker.None, null, default), BuiltInTypes.ResultOf(AgniType.Text, BuiltInTypes.JsonError));

    public static bool Contains(FunctionSymbol function) => ReferenceEquals(function, From) || ReferenceEquals(function, To);

    private static FunctionSymbol Make(string name, ParameterSymbol parameter, AgniType result) =>
        new(name, [parameter], result, isPublic: true, declaration: null, nameSpan: default, isBuiltIn: true);
}
