using System.Data.Common;
using System.Diagnostics;

namespace Agni.Runtime;

internal static class BusyDatabase
{
    internal const int DriverSeconds = 1;

    internal static async Task<T> Wait<T>(Func<Task<T>> work, CancellationToken stop)
    {
        while (true)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                return await work().ConfigureAwait(false);
            }
            catch (DbException error) when (!stop.IsCancellationRequested && DriverGaveUp(error, started))
            {
            }
        }
    }

    internal static Task Wait(Func<Task> work, CancellationToken stop) => Wait(async () =>
    {
        await work().ConfigureAwait(false);
        return true;
    }, stop);

    private static bool DriverGaveUp(DbException error, long started) =>
        DatabaseErrors.Code(error, "SqliteErrorCode") is 5 or 6
        && Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(DriverSeconds);
}
