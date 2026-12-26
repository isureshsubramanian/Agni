using Agni.Diagnostics;

namespace Agni.Semantics;

public static class WebLogNames
{
    public const string LogName = "log";

    public const int MostMessageLength = 200;

    public static FunctionSymbol Log { get; } = new(LogName, [], AgniType.Nothing, isPublic: true, declaration: null, nameSpan: default(TextSpan), isBuiltIn: true);

    public static bool IsLog(Symbol? symbol) => ReferenceEquals(symbol, Log);

    public static bool IsPersonal(FieldSymbol field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Declaration is { } declaration ? Agni.Syntax.PersonalWords.IsPersonal(declaration) : AccountTypes.IsAddress(field);
    }

    public static bool CanBeLogged(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            TypeKind.IntType or TypeKind.FloatType or TypeKind.Bool or TypeKind.Byte or TypeKind.Text => true,
            TypeKind.Range => type.Plain.Kind is TypeKind.IntType or TypeKind.FloatType or TypeKind.Byte or TypeKind.Text,
            TypeKind.CheckedText => WebValueTypes.IsDayOrMoment(type),
            TypeKind.Choice => type.Data is { IsBuiltIn: false } data && data.Cases.All(static made => made.Fields.Count == 0),
            _ => false,
        };
    }
}
