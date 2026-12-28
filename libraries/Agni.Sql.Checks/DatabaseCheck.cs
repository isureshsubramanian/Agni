using Agni.CheckedText;

namespace Agni.Sql.Checks;

public sealed class DatabaseCheck : IProjectCheck
{
    private const string NoConnection = "AGNI3741";
    private const string Mismatch = "AGNI3742";
    private const string ChangeRecordRequired = "AGNI3743";
    private const string ConnectionLost = "The connection to the database was lost while checking. Run the command again.";
    private const string Done = "Checked the database commands and saved " + DatabaseDescription.FileName + ".";

    public async Task<ProjectAnswer> CheckAsync(ProjectQuestion question, Action working, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(working);
        SqlRules rules = DatabaseText.RulesOf(question.Settings);
        bool changes = question.Settings.GetValueOrDefault("changes") == "true";
        var described = new Dictionary<(SqlUse, string), DescribedCommand>();
        var problems = new List<ProjectProblem>();
        IReadOnlyList<string> setup = [];
        string? advice = null;
        try
        {
            (RunningDatabase? opened, string? notOpened) = await RunningDatabase.OpenAsync(rules, cancellationToken).ConfigureAwait(false);
            if (opened is null)
            {
                return new ProjectAnswer([new ProjectProblem(NoConnection, notOpened ?? ConnectionLost, null)], null, Done);
            }

            await using (opened)
            {
                for (int i = 0; i < question.Texts.Count; i++)
                {
                    working();
                    if (await DescribeAsync(opened, rules, question.Texts[i], described, cancellationToken).ConfigureAwait(false) is { } problem)
                    {
                        problems.Add(new ProjectProblem(Mismatch, problem, i));
                    }
                }

                await KeepOtherProgramsAsync(opened, rules, question.Saved, described, working, cancellationToken).ConfigureAwait(false);
                working();
                if (changes && !await opened.HasChangeRecordAsync(cancellationToken).ConfigureAwait(false))
                {
                    problems.Add(new ProjectProblem(ChangeRecordRequired, null, null));
                    setup = rules.ChangeRecordSetup;
                }

                advice = await opened.AdviceAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (RunningDatabase.IsConnectionLost(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            problems.Add(new ProjectProblem(NoConnection, ConnectionLost, null));
        }

        string? saved = problems.Count > 0 ? null : new DatabaseDescription(rules.Engine, changes, [.. described.Values]).ToText();
        return new ProjectAnswer(problems, saved, Done) { Setup = setup, Advice = advice };
    }

    private static async Task<string?> DescribeAsync(RunningDatabase database, SqlRules rules, TextQuestion question,
        Dictionary<(SqlUse, string), DescribedCommand> described, CancellationToken stop)
    {
        SqlUse use = DatabaseText.UseOf(question);
        Dictionary<int, bool> lists = DatabaseText.ListsIn(question.Values);
        (SqlCommandText? sent, SqlProblem? problem) = SqlCommands.Check(question.Text, use, rules, lists);
        if (sent is null)
        {
            return problem?.Message ?? "Check the SQL command.";
        }

        if (!described.TryGetValue((use, question.Text), out DescribedCommand? command))
        {
            SqlCommandText? scalar = lists.Count == 0 ? sent : SqlCommands.Check(question.Text, use, rules).Command;
            if (scalar is null)
            {
                return "Check the values used in the SQL command.";
            }

            (command, string? refused) = await database.DescribeAsync(question.Text, use, scalar, stop).ConfigureAwait(false);
            if (command is null)
            {
                return refused;
            }

            described.Add((use, question.Text), command);
        }

        string[] types = [.. question.Values.Select(static value => value switch { "List<Int>" => "Int", "List<Text>" => "Text", _ => value })];
        return DatabaseFit.Problem(command, rules, types, question.Fields);
    }

    private static async Task KeepOtherProgramsAsync(RunningDatabase database, SqlRules rules, string? before,
        Dictionary<(SqlUse, string), DescribedCommand> described, Action working, CancellationToken stop)
    {
        if (before is null || DatabaseDescription.Read(before).Description is not { } saved || saved.Engine != rules.Engine)
        {
            return;
        }

        foreach (DescribedCommand old in saved.Commands.Where(command => !described.ContainsKey((command.Use, command.Written))))
        {
            working();
            if (SqlCommands.Check(old.Written, old.Use, rules).Command is { } scalar
                && (await database.DescribeAsync(old.Written, old.Use, scalar, stop).ConfigureAwait(false)).Command is { } kept)
            {
                described.Add((old.Use, old.Written), kept);
            }
        }
    }
}
