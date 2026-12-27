namespace Agni.Runtime;

public static class DatabaseTests
{
    private static readonly TimeSpan LongestEnd = TimeSpan.FromSeconds(5);

    private static readonly SemaphoreSlim OneTest = new(1, 1);

    private static int s_started;

    private static int s_ended;

    public static void Start()
    {
        ProgramStop.OwnProgram();
        AgniDatabase.ForTests = true;
        if (Interlocked.Exchange(ref s_started, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => End();
            AppDomain.CurrentDomain.UnhandledException += static (_, _) => End();
        }
    }

    public static async Task<T> InTestAsync<T>(Func<Task<T>> test, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);
        await OneTest.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool before = AgniDatabase.ForTests;
        AgniDatabase.ForTests = true;
        try
        {
            return await test().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await AgniDatabase.EndTest().ConfigureAwait(false);
            }
            finally
            {
                AgniDatabase.ForTests = before;
                OneTest.Release();
            }
        }
    }

    private static void End()
    {
        if (Interlocked.Exchange(ref s_ended, 1) != 0)
        {
            return;
        }

        try
        {
            Task.Run(AgniDatabase.EndTest).Wait(LongestEnd);
        }
        catch (AggregateException)
        {
            Console.Error.Write("The database of this test could not be put back by Agni; the database does it itself when the test program ends.\n");
        }
    }
}
