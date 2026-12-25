namespace Agni.Semantics;

public static partial class BuiltInTypes
{
    public static AgniType SettingsError { get; } = MakeSettingsError();

    public static bool IsSettingsError(AgniType type) => ReferenceEquals(type, SettingsError);

    private static AgniType MakeSettingsError()
    {
        AgniType type = AgniType.ForData(TypeKind.Record, SettingsTypes.ErrorName);
        var data = new DataTypeSymbol(SettingsTypes.ErrorName, type, isPublic: true, declaration: null, default);
        var made = new CaseSymbol(SettingsTypes.ErrorName, data, 0, null, default);
        made.Add(new FieldSymbol(SettingsTypes.ProblemsField, CollectionTypes.ListOf(AgniType.Text), made, 0, null, default));
        data.Add(made);
        return type;
    }
}
