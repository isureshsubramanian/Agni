using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal sealed class ActionSamples : IApprovedOperations
{
    internal const string Input = """{"id":12,"label":"new title"}""";
    internal const string Result = """{"label":"new title"}""";
    public RowProvider Provider { get; init; }
    internal bool Reviewed { get; set; } = true;
    internal bool Current { get; set; } = true;
    internal IReadOnlyList<string> Rows { get; set; } = [Result];
    internal ActionSql? Last { get; private set; }
    internal TaskCompletionSource? Wait { get; init; }

    public bool IsReviewed(string action, string text, bool changes) =>
        Reviewed && action is "preview" or "rename" or "view" or "add" or "remove" or "submit" or "count" or "sum"
            && text.Length > 0 && changes == (action is "rename" or "add" or "remove" or "submit");

    public async Task<IReadOnlyList<string>?> ExecuteAsync(ActionSql command, CancellationToken cancellationToken)
    {
        if (command.Name == "preview" && (!Current || command.GuestProof != "blue-pass" || command.Actor is not null))
        {
            return null;
        }

        Last = command;
        if (Wait is not null)
        {
            await Wait.Task.WaitAsync(cancellationToken);
        }

        return Rows;
    }
}
