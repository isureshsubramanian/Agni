using Agni.Core;

namespace Agni.Emit;

internal static class LeavingFunctions
{
    public static IReadOnlySet<CoreType> From(CoreProgram program)
    {
        var seen = new HashSet<CoreType>();
        var waiting = new Stack<CoreType>();
        foreach (CoreFunction function in program.Functions.Where(static f => f.IsPublic))
        {
            waiting.Push(function.ReturnType);
            foreach (CoreLocal parameter in function.Parameters)
            {
                waiting.Push(parameter.Type);
            }
        }

        foreach (CoreForeignTarget target in CoreForeignTargets.Of(program))
        {
            foreach (CoreType parameter in target.ParameterTypes.Where(static p => p.Kind == CoreTypeKind.Function))
            {
                waiting.Push(parameter);
            }
        }

        var functions = new HashSet<CoreType>();
        while (waiting.Count > 0)
        {
            CoreType type = waiting.Pop();
            if (!seen.Add(type))
            {
                continue;
            }

            if (type.Kind == CoreTypeKind.Function)
            {
                functions.Add(type);
            }

            foreach (CoreType argument in type.Arguments)
            {
                waiting.Push(argument);
            }

            if (type.IsData && program.FindDataType(type.Name) is { } data)
            {
                foreach (CoreField field in data.Cases.SelectMany(static c => c.Fields))
                {
                    waiting.Push(field.Type);
                }
            }
        }

        return functions;
    }

    public static bool Leaves(IReadOnlySet<CoreType> leaving, CoreType type) =>
        leaving.Contains(type) || leaving.Any(candidate =>
            (type.HoldsTypeParameter || candidate.HoldsTypeParameter) && Matches(candidate, type));

    private static bool SameTypeConstructor(CoreType left, CoreType right) =>
        !left.IsData || (CoreBuiltInData.IsOption(left) && CoreBuiltInData.IsOption(right))
        || (CoreBuiltInData.IsResult(left) && CoreBuiltInData.IsResult(right));

    private static bool Matches(CoreType left, CoreType right) =>
        left == right || left.Kind == CoreTypeKind.TypeParameter || right.Kind == CoreTypeKind.TypeParameter
        || (left.Kind == right.Kind && SameTypeConstructor(left, right) && left.Arguments.Count > 0
            && left.Arguments.Count == right.Arguments.Count && left.Arguments.Zip(right.Arguments, Matches).All(static match => match));
}
