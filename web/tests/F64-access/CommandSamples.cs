using Agni.Lock;
using Agni.Sql.Checks;
using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal static class CommandSamples
{
    internal static (DatabaseDescription Description, Baseline Review) CatalogInputs(ApprovedActions actions, RowProvider provider)
    {
        DatabaseEngine engine = Enum.Parse<DatabaseEngine>(provider.ToString());
        string number = provider == RowProvider.Sqlite ? "INTEGER" : "bigint";
        string text = provider == RowProvider.SqlServer ? "nvarchar" : "text";
        List<DescribedCommand> inspected = [];
        HashSet<BaselineLibraryText> reviews = [];
        foreach (RowAction action in actions.Actions)
        {
            ActionSql statement = ActionSql.Describe(action, provider)!;
            SqlUse use = statement.Changes ? SqlUse.Change : SqlUse.Read;
            if (!reviews.Add(new BaselineLibraryText("Agni.Sql", statement.Text, statement.Changes)))
            {
                continue;
            }

            SqlCommandText parsed = SqlCommands.Check(statement.Text, use, engine).Command!;
            string[] types = action.Name == "rename" ? [text, number, number, number, number] : [number, number];
            inspected.Add(new DescribedCommand(statement.Text, use, types, [new("label", text, false)]) { Sent = parsed.Sent });
        }

        return (new DatabaseDescription(engine, true, inspected), new Baseline([], [], 0) { LibraryTexts = [.. reviews] });
    }
}
