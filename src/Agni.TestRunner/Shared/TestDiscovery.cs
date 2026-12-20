using System.Reflection;

namespace Agni.TestRunner;

public static class TestDiscovery
{
    public const string NoGroup = "(no group)";

    public static IReadOnlyList<TestCase> Discover(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
            | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        var tests = new List<TestCase>();
        foreach (Type type in assembly.GetTypes())
        {
            foreach (MethodInfo method in type.GetMethods(All))
            {
                TestAttribute? marker = method.GetCustomAttribute<TestAttribute>();
                if (marker is null)
                {
                    continue;
                }

                string? group = GroupId.FromPath(marker.SourceFile);
                string? problem = group is null
                    ? "The test's source file is not inside a feature folder under the tests directory."
                    : SignatureProblem(method);
                if (problem is null && marker.Smoke && marker.FullGate)
                {
                    problem = "A test cannot be both Smoke and FullGate: smoke runs never include full-run-only tests.";
                }

                if (problem is null && marker.TimeoutSeconds != 0
                    && (marker.TimeoutSeconds <= RunnerOptions.DefaultTimeout.TotalSeconds || marker.TimeoutSeconds > 86_400))
                {
                    problem = "A test's own time limit (TimeoutSeconds) must be longer than the runner's default limit and at most 86400 seconds, or 0 for the runner's limit.";
                }

                TimeSpan? limit = marker.TimeoutSeconds > 0 ? TimeSpan.FromSeconds(marker.TimeoutSeconds) : null;
                tests.Add(new TestCase(group ?? NoGroup, $"{type.Name}.{method.Name}", marker.Smoke, method, problem, marker.FullGate, limit));
            }
        }

        tests.Sort(static (a, b) =>
        {
            int byGroup = string.CompareOrdinal(a.Group, b.Group);
            return byGroup != 0 ? byGroup : string.CompareOrdinal(a.Name, b.Name);
        });
        return tests;
    }

    private static string? SignatureProblem(MethodInfo method)
    {
        ParameterInfo[] parameters = method.GetParameters();
        bool ok = method.IsStatic
            && !method.IsGenericMethodDefinition
            && method.ReturnType == typeof(Task)
            && parameters.Length == 1
            && parameters[0].ParameterType == typeof(CancellationToken);
        return ok ? null : "A test must be written as: static async Task Name(CancellationToken cancellationToken).";
    }
}
