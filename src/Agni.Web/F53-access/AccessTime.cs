namespace Agni.Web.Access;

internal static class AccessTime
{
    internal static DateTimeOffset Now(TimeProvider clock) =>
        DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());

    internal static long Stored(DateTimeOffset moment) => moment.ToUnixTimeMilliseconds();

    internal static DateTimeOffset Read(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
}
