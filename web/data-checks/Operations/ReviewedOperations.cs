using AgniWeb.Front;
using AgniWatch;

namespace AgniWeb.Data.Checks;

public sealed class ReviewedOperations
{
    internal OperationStore Store { get; }
    internal Guid Application { get; }
    internal IEventLog History { get; }

    private ReviewedOperations(Guid application, OperationStore store, IEventLog history)
    {
        Application = application;
        Store = store;
        History = history;
    }

    public static IReadOnlyDictionary<string, string> ProposedCommands(string engine) => OperationSql.Propose(Engine(engine));

    public static ReviewedOperations? Open(Guid application, string engine, IReadOnlyDictionary<string, string> reviewed,
        OpenDataConnectionAsync open, IEventLog history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return OperationStore.Open(application, Engine(engine), open, reviewed, TimeProvider.System) is { } store
            ? new(application, store, history) : null;
    }

    private static RowProvider Engine(string engine) =>
        Enum.TryParse(engine, out RowProvider selected) && Enum.IsDefined(selected) && selected.ToString() == engine
            ? selected : throw new ArgumentException("Unsupported database.", nameof(engine));

    public Task<int> PruneAsync(CancellationToken cancellationToken) =>
        History.CanWrite ? Store.PruneAsync(cancellationToken) : Task.FromResult(0);
}
