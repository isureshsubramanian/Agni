namespace Agni.Semantics;

public static class SettingsTypes
{
    public const string ErrorName = "SettingsError";

    public const string ProblemsField = "problems";

    public static IReadOnlyList<string> MachineNames { get; } = ["PATH", "HOME", "USER", "TEMP", "TMP", "PWD", "SHELL"];

    public static IReadOnlyList<(string Prefix, string Owner)> TakenPrefixes { get; } =
        [("WEB_", "the web framework"), ("DOTNET_", ".NET"), ("ASPNETCORE_", "ASP.NET Core"), ("AGNI_", "Agni")];

    public const string DatabaseName = "DATABASE_URL";

    public static string SettingName(string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.ToUpperInvariant();
    }

    public static string? TakenBy(string setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (string.Equals(setting, DatabaseName, StringComparison.Ordinal))
        {
            return "the database";
        }

        if (MachineNames.Contains(setting, StringComparer.Ordinal))
        {
            return "every machine";
        }

        return TakenPrefixes.FirstOrDefault(taken => setting.StartsWith(taken.Prefix, StringComparison.Ordinal)).Owner;
    }

    public static bool IsPlainChoice(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type is { Kind: TypeKind.Choice, IsBuiltInData: false, Data: { IsKeeper: false } data } && data.Arguments.Count == 0
            && data.Cases.Count > 0 && data.Cases.All(static c => c.Fields.Count == 0);
    }

    public static bool CanHold(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            TypeKind.Option => type.Element!.Kind != TypeKind.Option && CanHold(type.Element),
            TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Text or TypeKind.Byte => true,
            TypeKind.Secret or TypeKind.CheckedText => true,
            TypeKind.Range => type.Base!.Kind != TypeKind.Option && CanHold(type.Base),
            TypeKind.Choice => IsPlainChoice(type),
            _ => false,
        };
    }

    public static bool IsSettingsRecord(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type is { Kind: TypeKind.Record, IsBuiltInData: false, Data: { IsKeeper: false } data } && data.Arguments.Count == 0 && data.Cases.Count == 1;
    }
}
