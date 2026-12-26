namespace Agni.Web.Access;

internal static class AccessMarks
{
    internal const string Invited = "invited";

    internal const string Closed = "#closed";

    internal const string Joining = "#joining";

    internal const string MailedPassword = "#mailed-password";

    internal const string PhoneRestartBy = "#phone-restart-by-";

    internal const string Server = "server";

    internal const string RolesLock = "lock:roles";

    internal static bool IsMark(string role) => role.StartsWith('#');

    internal static async ValueTask<bool> IsClosedAsync(IAccessTransaction transaction, long person, CancellationToken cancellationToken) =>
        await HasAsync(transaction, person, Closed, cancellationToken).ConfigureAwait(false);

    internal static async ValueTask<bool> HasAsync(IAccessTransaction transaction, long person, string mark, CancellationToken cancellationToken) =>
        (await transaction.ReadRolesAsync(person, cancellationToken).ConfigureAwait(false)).Contains(mark, StringComparer.Ordinal);

    internal static ValueTask LockRolesAsync(IAccessTransaction transaction, DateTimeOffset now, CancellationToken cancellationToken) =>
        transaction.WriteCounterAsync(RolesLock, new AttemptWindow(0, now), now.AddDays(400), cancellationToken);
}
