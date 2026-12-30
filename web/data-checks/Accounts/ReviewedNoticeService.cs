using System.Collections.Frozen;
using System.Data;
using System.Data.Common;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed record HeldNotice(string Reference, string Kind, long CreatedMs, long Attempt);

public enum NoticeResolution
{
    Unknown,
    ConfirmedAccepted,
    ConfirmedNotAccepted,
}

public sealed class ReviewedNoticeService
{
    private readonly RowProvider provider;
    private readonly OpenDataConnectionAsync open;
    private readonly TimeProvider time;
    private readonly FrozenDictionary<string, string> commands;

    private ReviewedNoticeService(RowProvider provider, OpenDataConnectionAsync open, TimeProvider time)
    {
        this.provider = provider;
        this.open = open;
        this.time = time;
        commands = Commands(provider);
    }

    public static IReadOnlyDictionary<string, string> ProposedCommands(string engine) => Commands(Engine(engine));

    public static ReviewedNoticeService? Open(string engine, IReadOnlyDictionary<string, string> reviewed, OpenDataConnectionAsync open) =>
        Open(engine, reviewed, open, TimeProvider.System);

    internal static ReviewedNoticeService? Open(string engine, IReadOnlyDictionary<string, string> reviewed,
        OpenDataConnectionAsync open, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(time);
        ReviewedNoticeService service = new(Engine(engine), open, time);
        return reviewed.Count == service.commands.Count && reviewed.All(item =>
            service.commands.TryGetValue(item.Key, out string? text) && text == item.Value) ? service : null;
    }

    private static RowProvider Engine(string engine) =>
        Enum.TryParse(engine, out RowProvider selected) && Enum.IsDefined(selected) && selected.ToString() == engine
            ? selected : throw new ArgumentException("Unsupported notice database.", nameof(engine));

    private static FrozenDictionary<string, string> Commands(RowProvider provider)
    {
        var account = ReviewedAccountService.ProposedCommands(provider.ToString());
        const string columns = "event_id, event_kind, at_ms, attempts from agni_messages where state = 1 and event_id > ";
        Dictionary<string, string> sql = new(StringComparer.Ordinal)
        {
            ["held"] = provider switch
            {
                RowProvider.Sqlite => "select " + columns + "@p1 order by event_id limit 32",
                RowProvider.Postgres => "select " + columns + "$1 order by event_id limit 32",
                RowProvider.SqlServer => "select top (32) " + columns + "@p1 order by event_id",
                _ => throw new InvalidDataException("Unsupported notice database."),
            },
            ["outcome"] = account["outcome"],
            ["accepted"] = account["accepted"],
        };
        return sql.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static bool IsReference(string reference) =>
        reference is { Length: 32 } && Guid.TryParseExact(reference, "N", out Guid id) && id != Guid.Empty && id.ToString("N") == reference;

    public async Task<IReadOnlyList<HeldNotice>> ListAsync(string? afterReference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (afterReference is not null && !IsReference(afterReference))
        {
            throw new ArgumentException("Use the last notice reference from the previous page.", nameof(afterReference));
        }

        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = DatabaseCommands.Prepare(db, null, provider, commands["held"], [afterReference ?? ""]);
        await using DbDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        List<HeldNotice> notices = [];
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string reference = await ColumnReader.ReadTextAsync(reader, 0, 32, 32, cancellationToken).ConfigureAwait(false);
            string kind = await ColumnReader.ReadTextAsync(reader, 1, 32, 32, cancellationToken).ConfigureAwait(false);
            long created = await reader.GetFieldValueAsync<long>(2, cancellationToken).ConfigureAwait(false);
            long attempt = await reader.GetFieldValueAsync<long>(3, cancellationToken).ConfigureAwait(false);
            if (notices.Count >= 32 || !IsReference(reference) || created < 0 || attempt <= 0
                || kind is not ("new-browser" or "device-added" or "device-removed"
                    or "recovery-requested" or "recovery-cancelled" or "recovery-handover"))
            {
                throw new InvalidDataException("The held notice is invalid.");
            }

            notices.Add(new(reference, kind, created, attempt));
        }

        return notices;
    }

    public async Task<bool> ResolveAsync(string reference, long attempt, NoticeResolution resolution, bool senderStopped,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!senderStopped || !IsReference(reference) || attempt <= 0
            || resolution is not (NoticeResolution.ConfirmedAccepted or NoticeResolution.ConfirmedNotAccepted))
        {
            return false;
        }

        try
        {
            long? acceptedAt = resolution == NoticeResolution.ConfirmedAccepted ? time.GetUtcNow().ToUnixTimeMilliseconds() : null;
            return await RecordAsync(provider, open, commands, reference, attempt, acceptedAt, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is DbException or InvalidDataException or InvalidOperationException or IOException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    internal static async Task<bool> RecordAsync(RowProvider provider, OpenDataConnectionAsync open,
        IReadOnlyDictionary<string, string> commands, string reference, long attempt, long? acceptedAt, CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using DbCommand outcome = DatabaseCommands.Prepare(db, tx, provider, commands["outcome"],
            [acceptedAt.HasValue ? 2L : 0L, reference, attempt]);
        if (await outcome.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            return false;
        }

        if (acceptedAt is long now)
        {
            await using DbCommand delivered = DatabaseCommands.Prepare(db, tx, provider, commands["accepted"], [now, reference]);
            if (await delivered.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) is not (0 or 1))
            {
                return false;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}
