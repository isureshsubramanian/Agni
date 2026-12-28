using Agni.CheckedText;

namespace Agni.Sql.Checks;

public sealed class DatabaseHandle : IHandleLibrary
{
    public string ModuleName => "sql";

    public string HandleName => "Database";

    public string ErrorName => "DbError";

    public string OpenName => string.Empty;

    public string BlockName => "transaction";

    public string Subject => "database";

    public string ExampleName => "db";

    public HandleSection? Section { get; } = new(
        "database",
        "This program uses a database, but agni.toml does not say which kind. Add a [database] section with kind = \"sqlite\", \"postgresql\" or \"sqlserver\". A library cannot use a database: write the command in the program that uses the library.")
    {
        AllowsChanges = "changes = true",
        CheckCommand = "agni database check",
        SavedAnswer = "agni.database.json",
    };

    public HandleAdvice Advice { get; } = new()
    {
        ReadInLoop = "Read all the rows with one command before the loop, for example with 'in ($1)' and a list.",
        ListPlace = "in ({value})",
    };

    public IReadOnlyList<HandleFunction> Functions { get; } =
    [
        new("read", HandleAnswer.Rows) { TakesText = true, HasMost = true, Example = "read(sql\"select ...\", most: 100)" },
        new("read_one", HandleAnswer.Row) { TakesText = true },
        new("change", HandleAnswer.Count) { TakesText = true, HasMost = true, Changes = true },
        new("change_read", HandleAnswer.Rows) { TakesText = true, HasMost = true, Changes = true },
        new("change_many", HandleAnswer.Count) { TakesText = true, HasMost = true, Changes = true, Many = true },
        new("for_user", HandleAnswer.Handle) { Values = [new("name", "Text")], Example = "for_user(\"ann\")" },
        new("with_limit", HandleAnswer.Handle)
        {
            Values =
            [
                new("seconds", "Int")
                {
                    Range = new(
                        1,
                        3_600,
                        "A time limit is at least 1 second. Write 1 or more, as in 'db.with_limit(120)'.",
                        "A time limit is at most 3,600 seconds, which is one hour. Write 3600 or less, as in 'db.with_limit(120)'."),
                },
            ],
            Example = "with_limit(120)",
        },
    ];
}
