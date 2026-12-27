using Agni.CheckedText;

namespace Agni.Database.Checks;

public sealed class DatabaseText : ITextLibrary
{
    private SavedAnswer? _last;

    public string Word => "sql";

    public bool StandsAlone => false;

    public TextAnswer Check(TextQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        Dictionary<int, bool>? lists = question.Function == "change_many" ? null : ListsIn(question.Values);
        (SqlCommandText? text, SqlProblem? problem) = SqlCommands.Check(question.Text, UseOf(question), EngineOf(question.Settings), lists);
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
        SavedAnswer? last = Volatile.Read(ref _last);
        if (last is null || !ReferenceEquals(last.Text, saved))
        {
            last = new SavedAnswer(saved, DatabaseDescription.Read(saved).Description);
            Volatile.Write(ref _last, last);
        }

        if (last.Description is not { } description)
        {
            return [Whole(question, "unreadable", "The saved answer of the database cannot be read. Run {check} again.")];
        }

        if (description.Engine != EngineOf(question.Settings))
        {
            return [Whole(question, "other", $"{DatabaseDescription.FileName} was made for another kind of database than agni.toml names. Run {{check}} again.")];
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
        else if (DatabaseFit.Problem(described, description.Engine, question.Values, question.Fields) is { } problem)
        {
            problems.Add(Whole(question, "fit", problem));
        }

        return problems;
    }

    internal static Dictionary<int, bool> ListsIn(IReadOnlyList<string> values)
    {
        var lists = new Dictionary<int, bool>();
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is "List<Int>" or "List<Text>")
            {
                lists.Add(i + 1, values[i] == "List<Int>");
            }
        }

        return lists;
    }

    internal static SqlUse UseOf(TextQuestion question) => question.Function.StartsWith("change", StringComparison.Ordinal) ? SqlUse.Change : SqlUse.Read;

    internal static DatabaseEngine EngineOf(IReadOnlyDictionary<string, string> settings) =>
        DatabaseDescription.EngineNamed(settings["kind"]) ?? throw new ArgumentException("The settings name no kind of database.", nameof(settings));

    private static TextProblem Whole(TextQuestion question, string kind, string message) => new(message, 0, question.Text.Length) { Kind = kind };

    private sealed record SavedAnswer(string Text, DatabaseDescription? Description);
}
