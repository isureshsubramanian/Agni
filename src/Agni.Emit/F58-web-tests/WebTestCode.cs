using Agni.Core;

namespace Agni.Emit;

internal static class WebTestCode
{
    public static bool IsUsed(CoreProgram program) =>
        HasTestTypes(program) && program.Functions.Concat(program.Tests).Any(static function => CheckedReach.WebTests(function).StartsServer);

    public static CoreProgram WithoutTestParts(CoreProgram program)
    {
        if (!HasTestTypes(program) && !program.Functions.Any(static function => function.MakesTestSecret))
        {
            return program;
        }

        var left = new HashSet<string>(StringComparer.Ordinal);
        var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions)
        {
            (IReadOnlyList<string> next, bool testParts, _) = CheckedReach.WebTests(function);
            if (testParts || function.MakesTestSecret || CoreWebTests.IsTestType(function.ReturnType) || function.Parameters.Any(static parameter => CoreWebTests.IsTestType(parameter.Type)))
            {
                left.Add(function.Name);
            }

            foreach (string called in next)
            {
                if (!callers.TryGetValue(called, out List<string>? known))
                {
                    callers[called] = known = [];
                }

                known.Add(function.Name);
            }
        }

        var waiting = new Stack<string>(left);
        while (waiting.TryPop(out string? name))
        {
            foreach (string caller in callers.GetValueOrDefault(name) ?? [])
            {
                if (left.Add(caller))
                {
                    waiting.Push(caller);
                }
            }
        }

        HashSet<(string, string)> gone = [.. program.InterfaceImplementations.Where(pair => left.Contains(pair.Value)).Select(static pair => (pair.Key.Record, pair.Key.Interface))];
        return program with
        {
            InterfaceImplementations = program.InterfaceImplementations.Where(pair => !gone.Contains((pair.Key.Record, pair.Key.Interface))).ToDictionary(),
            ProvidedInterfaces = program.ProvidedInterfaces.ToDictionary(static pair => pair.Key,
                string[] (pair) => [.. pair.Value.Where(name => !gone.Contains((pair.Key, name)))]),
            Functions = [.. program.Functions.Where(function => !left.Contains(function.Name))],
            DataTypes = [.. program.DataTypes.Where(static type => !CoreWebTests.IsTestType(type.Name) && !type.TypeArguments.Any(CoreWebTests.IsTestType))],
        };
    }

    private static bool HasTestTypes(CoreProgram program) => program.DataTypes.Any(static type => CoreWebTests.IsTestType(type.Name));
}
