namespace Agni.Runtime;

public static class LibraryTests
{
    private static readonly TimeSpan LongestEnd = TimeSpan.FromSeconds(5);
    private static readonly SemaphoreSlim OneTest = new(1, 1);
    private static readonly AsyncLocal<Scope?> Local = new();
    private static Scope? s_process;

    public static bool IsActive => Current is not null;

    internal static Scope? Current => Local.Value ?? Volatile.Read(ref s_process);

    public static void Start()
    {
        ProgramStop.OwnProgram();
        if (Interlocked.CompareExchange(ref s_process, new Scope(), null) is null)
        {
            AppDomain.CurrentDomain.ProcessExit += static (_, _) => End();
            AppDomain.CurrentDomain.UnhandledException += static (_, _) => End();
        }
    }

    public static async Task<T> InTestAsync<T>(Func<CancellationToken, Task<T>> test, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);
        await OneTest.WaitAsync(cancellationToken).ConfigureAwait(false);
        Scope? before = Local.Value;
        var scope = new Scope();
        Local.Value = scope;
        try
        {
            return await test(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await scope.EndAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                Local.Value = before;
                OneTest.Release();
            }
        }
    }

    private static void End()
    {
        Scope? scope = Interlocked.Exchange(ref s_process, null);
        if (scope is null)
        {
            return;
        }

        try
        {
            Task.Run(() => scope.EndAsync(CancellationToken.None), CancellationToken.None).Wait(LongestEnd, CancellationToken.None);
        }
        catch (AggregateException)
        {
            Console.Error.Write("An open library could not finish cleaning up this test.\n");
        }
    }

    internal sealed class Scope
    {
        private readonly HashSet<LibraryHandle> _opened = new(ReferenceEqualityComparer.Instance);

        internal void Opened(LibraryHandle handle)
        {
            lock (_opened)
            {
                _opened.Add(handle);
            }
        }

        internal Task EndAsync(CancellationToken cancellationToken)
        {
            LibraryHandle[] handles;
            lock (_opened)
            {
                handles = [.. _opened];
                _opened.Clear();
            }

            return Task.WhenAll(handles.Select(handle => EndHandleAsync(handle, cancellationToken)));
        }

        private static async Task EndHandleAsync(LibraryHandle handle, CancellationToken cancellationToken) =>
            await handle.EndTestAsync(cancellationToken).ConfigureAwait(false);
    }
}
