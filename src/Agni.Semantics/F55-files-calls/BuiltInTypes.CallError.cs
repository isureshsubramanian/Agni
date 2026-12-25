namespace Agni.Semantics;

public static partial class BuiltInTypes
{
    public const string CallErrorName = "CallError";

    public const string StatusCase = "Status";

    public const string StatusField = "code";

    public static IReadOnlyList<string> CallErrorCases { get; } = ["TimedOut", "Unreachable", StatusCase, "BadAnswer", "NotSent"];

    public static AgniType CallError { get; } = MakeCallError();

    public static bool IsCallError(AgniType type) => ReferenceEquals(type, CallError);

    private static AgniType MakeCallError()
    {
        AgniType type = AgniType.ForData(TypeKind.Choice, CallErrorName);
        var data = new DataTypeSymbol(CallErrorName, type, isPublic: true, declaration: null, default);
        for (int i = 0; i < CallErrorCases.Count; i++)
        {
            var made = new CaseSymbol(CallErrorCases[i], data, i, null, default);
            if (string.Equals(CallErrorCases[i], StatusCase, StringComparison.Ordinal))
            {
                made.Add(new FieldSymbol(StatusField, AgniType.IntType, made, 0, null, default));
            }

            data.Add(made);
        }

        return type;
    }
}
