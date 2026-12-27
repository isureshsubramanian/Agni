using System.Globalization;
using Agni.CheckedText;
using Agni.Semantics;

namespace Agni.Database.Checks;

public sealed class DatabaseText : ITextLibrary
{
    private (string Text, DatabaseDescription? Description) _last;

    public string Word => "sql";

    public bool StandsAlone => false;

    public TextAnswer Check(TextQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        var lists = new Dictionary<int, bool>();
        for (int i = 0; i < question.Values.Count && question.Function != "change_many"; i++)
        {
            if (question.Values[i] is "List<Int>" or "List<Text>")
            {
                lists.Add(i + 1, question.Values[i] == "List<Int>");
            }
        }

        (SqlCommandText? text, SqlProblem? problem) = SqlCommands.Check(question.Text, UseOf(question), EngineOf(question), lists.Count == 0 ? null : lists);
        return text is null
            ? new TextAnswer(string.Empty, 0, new TextProblem(problem?.Message ?? "this command is not allowed", problem?.Offset ?? 0, problem?.Length ?? question.Text.Length))
            : new TextAnswer(text.Sent, text.Values, null)
            {
                Notes = new Dictionary<string, IReadOnlyList<string>>
                {
                    ["verb"] = [text.Verb],
                    ["table"] = text.InsertTable is { } table ? [table] : [],
                    ["columns"] = text.InsertColumns,
                },
            };
    }

    public IReadOnlyList<TextProblem> CheckSaved(TextQuestion question, string saved)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (!ReferenceEquals(_last.Text, saved))
        {
            _last = (saved, DatabaseDescription.Read(saved).Description);
        }

        if (_last.Description is not { } description)
        {
            return [Whole(question, "unreadable", "The saved answer of the database cannot be read. Run {check} again.")];
        }

        var problems = new List<TextProblem>();
        SqlUse use = UseOf(question);
        if (use == SqlUse.Change && !description.HasChangeRecord)
        {
            problems.Add(Whole(question, "record", "The database has no table for the record of changes, so this program may not change data yet. Run {check}; it shows the command that creates the table."));
        }

        if (description.Find(question.Text, use) is not { } described)
        {
            problems.Add(Whole(question, "new", "This command is new or changed, and it was not checked against the database yet. Run {check}."));
        }
        else if (DatabaseFit.Problem(described, EngineOf(question), question.Values, question.Fields?.Select(static f => new HandleField(f.Name, f.Type)).ToArray()) is { } problem)
        {
            problems.Add(Whole(question, "fit", problem));
        }

        return problems;
    }

    private static TextProblem Whole(TextQuestion question, string kind, string message) => new(message, 0, question.Text.Length) { Kind = kind };

    private static SqlUse UseOf(TextQuestion question) => question.Function.StartsWith("change", StringComparison.Ordinal) ? SqlUse.Change : SqlUse.Read;

    private static DatabaseEngine EngineOf(TextQuestion question) => question.Settings["kind"] switch
    {
        "sqlite" => DatabaseEngine.Sqlite,
        "postgresql" => DatabaseEngine.Postgres,
        "sqlserver" => DatabaseEngine.SqlServer,
        var other => throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Unknown kind {other}.")),
    };
}
