namespace Agni.Semantics;

public static class AccountTypes
{
    public const string UserName = "User";

    public const string MessageName = "AccountMessage";

    public const string UserKey = "user";

    public const string HasName = "has";

    public const string IdField = "id";

    public const string EmailField = "email";

    public const string RolesField = "roles";

    public const string KindField = "kind";

    public const string ToField = "to";

    public const string SubjectField = "subject";

    public const string TextField = "text";

    public const int RolesIndex = 2;

    public static FunctionSymbol Has { get; } = new(
        HasName,
        [new ParameterSymbol("role", AgniType.Error, ParameterMarker.None, null, default)],
        AgniType.Bool,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true);

    public static bool IsUser(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return IsMade(type, UserName);
    }

    public static bool IsMessage(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return IsMade(type, MessageName);
    }

    internal static DataTypeSymbol MakeUser() =>
        Make(UserName, (IdField, AgniType.IntType), (EmailField, WebValueTypes.Email), (RolesField, CollectionTypes.SetOf(AgniType.Text)));

    internal static DataTypeSymbol MakeMessage() =>
        Make(MessageName, (KindField, AgniType.Text), (ToField, WebValueTypes.Email), (SubjectField, AgniType.Text), (TextField, WebValueTypes.Secret));

    internal static bool IsAddress(FieldSymbol field) =>
        field.Declaration is null && field.Name is EmailField or ToField && (IsUser(field.Owner.Owner.Type) || IsMessage(field.Owner.Owner.Type));

    private static bool IsMade(AgniType type, string name) =>
        type.Kind == TypeKind.Record && type.Data is { Definition: { Declaration: null } definition } && definition.Name == name && definition.TypeParameters.Count == 0;

    private static DataTypeSymbol Make(string name, params (string Name, AgniType Type)[] fields)
    {
        var data = new DataTypeSymbol(name, AgniType.ForData(TypeKind.Record, name), isPublic: true, declaration: null, default);
        var made = new CaseSymbol(name, data, 0, null, default);
        for (int at = 0; at < fields.Length; at++)
        {
            made.Add(new FieldSymbol(fields[at].Name, fields[at].Type, made, at, null, default));
        }

        data.Add(made);
        return data;
    }
}
