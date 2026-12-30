using System.Text.Json;

namespace AgniWeb.Front;

internal interface IApprovedOperations
{
    RowProvider Provider { get; }
    bool IsReviewed(string action, string text, bool changes);
    Task<IReadOnlyList<string>?> ExecuteAsync(ActionSql command, CancellationToken cancellationToken);
}

internal sealed class ActionVisit(ActionRoute route, long? actor, IReadOnlyList<string> roles, JsonElement input, long allowance) : IDisposable
{
    private readonly CancellationTokenSource ended = new();
    private readonly Lock lifetime = new();
    private long remaining = allowance;
    private int closed;

    public void Dispose()
    {
        lock (lifetime)
        {
            if (closed != 0)
            {
                return;
            }

            Volatile.Write(ref closed, 1);
        }

        ended.Cancel();
        ended.Dispose();
    }

    internal async Task<IReadOnlyList<string>?> RunAsync(string name, IApprovedOperations operations, string? proof,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref closed) != 0 || route.Actions.FirstOrDefault(a => a.Name == name) is not { } action)
        {
            return null;
        }

        RowOperation? operation = RowOperation.Bind(action, actor, roles, input, proof);
        if (operation is null)
        {
            return null;
        }

        using CancellationTokenSource? stop = Link(cancellationToken);
        if (stop is null)
        {
            return null;
        }

        long requested = action.Effect is ReadMany many ? many.Most : operation.Output.Length == 0 ? 0 : 1;
        long reserved = Reserve(requested);
        if (requested > 0 && reserved == 0)
        {
            return null;
        }

        stop.Token.ThrowIfCancellationRequested();
        ActionSql? command = ActionSql.Prepare(operation with { Limit = reserved }, operations.Provider);
        if (command is null || !operations.IsReviewed(command.Name, command.Text, command.Changes))
        {
            Interlocked.Add(ref remaining, reserved);
            return null;
        }

        stop.Token.ThrowIfCancellationRequested();
        IReadOnlyList<string>? rows = await operations.ExecuteAsync(command, stop.Token).ConfigureAwait(false);
        stop.Token.ThrowIfCancellationRequested();
        if (rows is null || rows.Count > reserved || operation.Output.Length == 0 && rows.Count != 0
            || action.Effect.IsTotal && rows.Count != 1)
        {
            return null;
        }

        string[] clean = new string[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            stop.Token.ThrowIfCancellationRequested();
            (string text, bool right, string detail) = DataCheck.CheckGiven(rows[i], operation.Output);
            if (!right || detail.Length != 0)
            {
                return null;
            }

            clean[i] = text;
        }

        Interlocked.Add(ref remaining, reserved - clean.Length);
        return clean;
    }

    private CancellationTokenSource? Link(CancellationToken cancellationToken)
    {
        lock (lifetime)
        {
            return closed == 0 ? CancellationTokenSource.CreateLinkedTokenSource(ended.Token, cancellationToken) : null;
        }
    }

    private long Reserve(long requested)
    {
        long available;
        long reserved;
        do
        {
            available = Interlocked.Read(ref remaining);
            reserved = Math.Min(available, requested);
        }
        while (Interlocked.CompareExchange(ref remaining, available - reserved, available) != available);
        return reserved;
    }
}

internal sealed record RowOperation(RowAction Action, long? Actor, JsonElement Key, IReadOnlyDictionary<string, JsonElement> Writes,
    Field[] Output, long Limit, bool HasRole)
{
    internal string? GuestProof { get; init; }

    internal static RowOperation? Bind(RowAction action, long? actor, IReadOnlyList<string> roles, JsonElement input, string? proof)
    {
        (Field? selector, Field[] writes, Field[] output) = action.Effect.Fields();
        JsonElement key = selector is null ? default : input.GetProperty(selector.Name);
        if (actor is null && action.RequireAll.Any(static condition => condition is MemberOf))
        {
            return null;
        }

        bool hasRole = false;
        switch (action.Allow)
        {
            case PublicAccess:
                break;
            case ProofForOne when selector is not null && Operations.DataCall.HasProof(proof):
                actor = null;
                break;
            case Identified identified when actor is > 0:
                hasRole = identified.AnyOf.OfType<Role>().Any(reason => roles.Contains(reason.Name, StringComparer.Ordinal));
                if (!hasRole && !identified.AnyOf.Any(static reason => reason is Owner or Related))
                {
                    return null;
                }

                break;
            default:
                return null;
        }

        Dictionary<string, JsonElement> values = writes.ToDictionary(static f => f.Name, f => input.GetProperty(f.Name), StringComparer.Ordinal);
        return new(action, actor, key, values, output, 0, hasRole)
        {
            GuestProof = action.Allow is ProofForOne ? proof : null,
        };
    }
}
