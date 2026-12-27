using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal static class JsonCode
{
    public static ClrType Input { get; } = ClrType.Runtime(RuntimeData.Namespace, nameof(JsonInput));

    public static ClrType Output { get; } = ClrType.Runtime(RuntimeData.Namespace, nameof(JsonOutput));

    public static ClrType Steps { get; } = ClrType.Runtime(RuntimeData.Namespace, nameof(AgniJson));

    public static string? OldestVersion(CoreProgram program) => CoreJson.IsUsed(program) ? JsonVersion.Oldest : null;

    public static bool IsJsonType(ClrType type) =>
        type.Equals(Input) || type.Equals(Output)
        || (type.Namespace == RuntimeData.Namespace && type.Name is nameof(JsonError) or nameof(JsonProblem));

    public static DataTypeWriter Describe(RuntimeData runtime, CoreType type)
    {
        bool isError = type.Equals(CoreBuiltInData.JsonErrorType);
        ClrType made = CodeGenerator.ClrTypeOf(type);
        ClrType second = isError ? CodeGenerator.ClrTypeOf(CoreType.ListOf(CoreBuiltInData.JsonProblemType)) : ClrType.AgniText;
        (string first, string last) = isError ? (nameof(JsonError.Kind), nameof(JsonError.Problems)) : (nameof(JsonProblem.Place), nameof(JsonProblem.Message));
        var data = new DataTypeWriter(type.Name, made, isChoice: false);
        data.AddRuntime(
            type.Name,
            made,
            [new NamedParameter(first, ClrType.AgniText), new NamedParameter(last, second)],
            runtime.Method(made, ".ctor", ClrType.AgniText, second),
            [runtime.Method(made, "get_" + first), runtime.Method(made, "get_" + last)]);
        return data;
    }
}

internal sealed partial class CodeGenBody
{
    private bool WriteJson(CorePrimitive primitive)
    {
        if (!CoreJson.Has(primitive.Operation))
        {
            return false;
        }

        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteExpression(argument);
        }

        ClrType[] parameters = [.. primitive.Arguments.Select(static a => CodeGenerator.ClrTypeOf(a.Type))];
        if (primitive.Operation is CoreOperation.JsonOpen or CoreOperation.JsonStart)
        {
            LoadSequencePointLocation(primitive.Span);
            parameters = [.. parameters, _context.Library.SourceLocation];
        }

        _method.Call(_context.Runtime.Method(JsonCode.Steps, CoreJson.Method(primitive.Operation), parameters));
        return true;
    }
}
