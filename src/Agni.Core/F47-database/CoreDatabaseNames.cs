using System.Text;
using Agni.Semantics;

namespace Agni.Core;

public static class CoreDatabaseNames
{
    public const string BadRow = "BadRow";

    public const string NotInterpreted = "The reference interpreter does not run database calls, so this part of the program was not run.";

    public static string Engine(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => "sqlite",
        DatabaseEngine.Postgres => "postgresql",
        DatabaseEngine.SqlServer => "sqlserver",
        _ => throw new ArgumentOutOfRangeException(nameof(engine), "This database kind has no name."),
    };
}

public static partial class CoreBuiltInData
{
    internal const int DatabaseErrorMessage = 1;

    public static CoreType DatabaseErrorType { get; } = CoreType.Data(CoreTypeKind.Record, DatabaseTypes.ErrorName);

    private static bool IsDatabaseError(AgniType type) =>
        string.Equals(type.Name, DatabaseTypes.ErrorName, StringComparison.Ordinal) && type.Data is { Declaration: null };

    private static CoreDataType DescribeDatabaseError() =>
        new(
            DatabaseTypes.ErrorName,
            IsChoice: false,
            IsPublic: true,
            [new CoreCase(DatabaseTypes.ErrorName, 0, [new CoreField(DatabaseTypes.KindField, CoreType.Text), new CoreField(DatabaseTypes.MessageField, CoreType.Text)])],
            default)
        { Origin = CoreDataOrigin.DatabaseError };
}

public static partial class CorePrinter
{
    private static bool DatabaseExpression(StringBuilder text, CoreExpression expression)
    {
        IReadOnlyList<CoreExpression> parts;
        switch (expression)
        {
            case CoreDatabaseCall call:
                text.Append("(database-call ").Append(call.Action);
                if (call.Command is { } command)
                {
                    text.Append(' ');
                    Expression(text, new CoreConstant(CoreType.Text, command.Written, call.Span));
                }

                if (call.Fields.Count > 0)
                {
                    text.Append(" [").AppendJoin(", ", call.Fields.Select(static f => f.Name + ":" + f.Type)).Append(']');
                }

                parts = call.Parts;
                break;
            case CoreDatabaseValue value:
                text.Append("(database ").Append(value.Part);
                parts = value.Arguments;
                break;
            default:
                return false;
        }

        foreach (CoreExpression part in parts)
        {
            text.Append(' ');
            Expression(text, part);
        }

        text.Append(')');
        return true;
    }
}
