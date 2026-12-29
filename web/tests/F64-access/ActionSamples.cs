using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal sealed class ActionSamples : IApprovedOperations, ICurrentProof
{
    internal const string Input = """{"id":12,"label":"new title"}""";
    internal const string Result = """{"label":"new title"}""";
    public RowProvider Provider { get; init; }
    internal bool Reviewed { get; set; } = true;
    internal bool Current { get; set; } = true;
    internal IReadOnlyList<string> Rows { get; set; } = [Result];
    internal ActionSql? Last { get; private set; }
    internal TaskCompletionSource? Wait { get; init; }

    public bool Covers(string action, string table, JsonElement key) =>
        Current && action == "preview" && table == "entry" && key.GetInt64() == 12;

    public bool IsReviewed(string action, string text, bool changes) =>
        Reviewed && action is "preview" or "rename" or "view" or "add" or "remove"
            && text.Length > 0 && changes == (action is "rename" or "add" or "remove");

    public async Task<IReadOnlyList<string>?> ExecuteAsync(ActionSql command, CancellationToken cancellationToken)
    {
        Last = command;
        if (Wait is not null)
        {
            await Wait.Task.WaitAsync(cancellationToken);
        }

        return Rows;
    }
}
