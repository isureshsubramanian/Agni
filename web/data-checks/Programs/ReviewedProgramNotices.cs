using System.Data;
using System.Data.Common;
using System.Security.Cryptography.X509Certificates;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed partial class ReviewedProgramNotices
{
    internal const string Kind = "program-key-expiring";
    private readonly RowProvider provider;
    private readonly OpenDataConnectionAsync open;
    private readonly IReadOnlyDictionary<string, string> commands;

    private ReviewedProgramNotices(RowProvider provider, OpenDataConnectionAsync open)
    {
        this.provider = provider;
        this.open = open;
        commands = Commands(provider);
    }

    public static ReviewedProgramNotices? Open(string engine, IReadOnlyDictionary<string, string> reviewed, OpenDataConnectionAsync open)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        ArgumentNullException.ThrowIfNull(open);
        ReviewedProgramNotices service = new(Engine(engine), open);
        return reviewed.Count == service.commands.Count && reviewed.All(item =>
            service.commands.TryGetValue(item.Key, out string? text) && text == item.Value) ? service : null;
    }

    public ProgramNoticeDelivery CreateSender(Uri endpoint, int maximumAttempts, int perMinute,
        X509Certificate2 clientCertificate, X509Certificate2 serviceCertificate) =>
        new(provider, open, commands, endpoint, maximumAttempts, perMinute, clientCertificate, serviceCertificate);

    internal static bool ValidReference(string reference) =>
        reference is { Length: 32 } && Guid.TryParseExact(reference, "N", out Guid id) && id != Guid.Empty && id.ToString("N") == reference;

    public async Task<IReadOnlyList<HeldNotice>> ListAsync(string? afterReference, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (afterReference is not null && !ValidReference(afterReference))
        {
            throw new ArgumentException("Use the last notice reference from the previous page.", nameof(afterReference));
        }

        string after = afterReference is null ? "" : ProgramRegistration.Prefix + afterReference;
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = DatabaseCommands.Prepare(db, null, provider, commands["held"], [after]);
        await using DbDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
        List<HeldNotice> notices = [];
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string id = await ColumnReader.ReadTextAsync(reader, 0, 45, 45, cancellationToken).ConfigureAwait(false);
            long created = await reader.GetFieldValueAsync<long>(1, cancellationToken).ConfigureAwait(false);
            long attempt = await reader.GetFieldValueAsync<long>(2, cancellationToken).ConfigureAwait(false);
            if (notices.Count >= 32 || !ProgramRegistration.ValidId(id) || created < 0 || attempt <= 0)
            {
                throw new InvalidDataException("The held program notice is invalid.");
            }

            notices.Add(new(id[ProgramRegistration.Prefix.Length..], Kind, created, attempt));
        }

        return notices;
    }

    public async Task<bool> ResolveAsync(string reference, long attempt, NoticeResolution resolution, bool senderStopped,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!senderStopped || !ValidReference(reference) || attempt <= 0
            || resolution is not (NoticeResolution.ConfirmedAccepted or NoticeResolution.ConfirmedNotAccepted))
        {
            return false;
        }

        try
        {
            return await RecordAsync(provider, open, commands, ProgramRegistration.Prefix + reference, attempt,
                resolution == NoticeResolution.ConfirmedAccepted, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is DbException or InvalidDataException or InvalidOperationException or IOException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    internal static async Task<bool> RecordAsync(RowProvider provider, OpenDataConnectionAsync open,
        IReadOnlyDictionary<string, string> commands, string id, long attempt, bool accepted, CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand command = DatabaseCommands.Prepare(db, null, provider, commands["outcome"], [accepted ? 2L : 0L, id, attempt]);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }
}
