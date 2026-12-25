namespace Agni.Runtime;

public static class SettingsKinds
{
    public const string Text = "Text";

    public const string Secret = "Secret";

    public const string Whole = "Int";

    public const string Real = "Float";

    public const string Bool = "Bool";

    public const string Byte = "Byte";

    public const string ChoicePrefix = "choice:";

    public const char CaseSeparator = ',';

    public const string Missing = "it is missing";

    public const string RuleBroken = "it breaks that rule";

    public static string Choice(IEnumerable<string> cases) => ChoicePrefix + string.Join(CaseSeparator, cases);

    public static IReadOnlyList<string> Cases(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return kind.StartsWith(ChoicePrefix, StringComparison.Ordinal) ? kind[ChoicePrefix.Length..].Split(CaseSeparator) : [];
    }

    public static string Wanted(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return kind switch
        {
            Text => "a text",
            Secret => "a secret text",
            Whole => "a whole number such as 42",
            Real => "a number such as 2.5",
            Bool => "true or false",
            Byte => "a whole number from 0 to 255",
            _ when kind.StartsWith(ChoicePrefix, StringComparison.Ordinal) => "one of " + string.Join(", ", Cases(kind)),
            _ => WebValueChecks.Wanted(kind),
        };
    }

    public static string Line(string name, string wanted, string wrong) => name + ": wanted " + wanted + "; " + wrong;
}
