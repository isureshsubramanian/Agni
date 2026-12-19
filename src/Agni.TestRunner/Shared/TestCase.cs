using System.Reflection;

namespace Agni.TestRunner;

public sealed record TestCase(string Group, string Name, bool Smoke, MethodInfo Method, string? Problem);

public enum TestOutcome
{
    Passed,
    Failed,
    Cancelled,
}

public sealed record TestResult(string Group, string Name, TestOutcome Outcome, TimeSpan Duration, string? Message);
