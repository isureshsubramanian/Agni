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
        type.HoldsTypeParameter ? leaving.Any(static t => t.HoldsTypeParameter) : leaving.Contains(type);
}
