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

    private static bool IsDatabaseError(AgniType type) =>
        type.IsHandleError;

    private static CoreDataType DescribeDatabaseError(string name) =>
        new(
            name,
            IsChoice: false,
            IsPublic: true,
            [new CoreCase(name, 0, [new CoreField(DatabaseTypes.KindField, CoreType.Text), new CoreField(DatabaseTypes.MessageField, CoreType.Text)])],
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
                text.Append("(database-call ").Append(call.Package).Append(call.Package is null ? string.Empty : ".").Append(call.Function ?? call.Action.ToString());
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
