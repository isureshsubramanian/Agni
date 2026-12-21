namespace Agni.Runtime;

public static class RangeChecks
{
    public static string RuleDetails(string type, string rule) =>
        "a value does not fit " + type + " where " + rule;

    public static void RuleAt(string type, string rule, string parameter, string path, SourceLocation location) =>
        ProgramStop.Stop(StopKind.RangeRuleBroken, location,
            path.Length == 0 ? RuleDetails(type, rule) : parameter + path + " does not fit " + type + " where " + rule);

    public static void GivenBackAt(string giver, string type, string rule, string what, string path, SourceLocation location) =>
        ProgramStop.Stop(StopKind.RangeRuleBroken, location, giver + " a value that does not fit " + type + " where " + rule + " in " + what + path);

    public static void Rule(bool kept, string type, string rule, SourceLocation location)
    {
        if (!kept)
        {
            ProgramStop.Stop(StopKind.RangeRuleBroken, location, RuleDetails(type, rule));
        }
    }
}
