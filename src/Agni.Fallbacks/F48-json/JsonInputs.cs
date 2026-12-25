using Agni.Core;
using Agni.Semantics;

namespace Agni.Fallbacks;

internal static class JsonInputs
{
    private const int MostProblems = 20;

    private static readonly string[] Kinds = ["DoesNotFit", "NotJson", "TooLarge", "CannotWrite"];

    private static readonly CoreDataType Problem = new(
        JsonTypes.ProblemName,
        IsChoice: false,
        IsPublic: true,
        [new CoreCase(JsonTypes.ProblemName, 0, [new CoreField(JsonTypes.PlaceField, CoreType.Text), new CoreField(JsonTypes.MessageField, CoreType.Text)])],
        default)
    { Origin = CoreDataOrigin.Json };

    public static IReadOnlyList<CoreCase> CasesToMake(CoreDataType data, CoreProgram program)
    {
        if (!data.IsChoice)
        {
            return data.Cases;
        }

        CoreCase[] kept = [.. data.Cases.Where(made => !made.Fields.Any(f => IsJson(f.Type, program)))];
        return kept.Length > 0 ? kept : data.Cases;
    }

    public static Generated[] AsRealError(CoreDataType data, Generated[] fields)
    {
        if (data.Origin != CoreDataOrigin.Json)
        {
            return fields;
        }

        return data.Name == JsonTypes.ProblemName
            ? [Filled(fields[0], "the whole text"), Filled(fields[1], "does not fit")]
            : [Kinds.Contains(fields[0].Value) ? fields[0] : ValueMaker.OfText(Kinds[0]), Problems(fields[1])];
    }

    private static Generated Filled(Generated text, string usual) => text.Value is "" ? ValueMaker.OfText(usual) : text;

    private static Generated Problems(Generated list) => list.Parts.Count switch
    {
        0 => ValueMaker.OfList(list.Type!, [ValueMaker.OfData(CoreBuiltInData.JsonProblemType, Problem, Problem.Cases[0], [ValueMaker.OfText(string.Empty), ValueMaker.OfText(string.Empty)])]),
        > MostProblems => ValueMaker.OfList(list.Type!, [.. list.Parts.Take(MostProblems)]),
        _ => list,
    };

    private static bool IsJson(CoreType type, CoreProgram program) => type.IsData && program.FindDataType(type.Name) is { Origin: CoreDataOrigin.Json };
}
