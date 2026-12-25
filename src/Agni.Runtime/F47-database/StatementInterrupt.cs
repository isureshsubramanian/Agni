namespace Agni.Runtime;

internal sealed class StatementInterrupt : IDisposable
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);
    private readonly Lock gate = new();
    private readonly Action send;
    private readonly CancellationTokenRegistration registration;
    private Timer? repeat;
    private bool over;

    internal StatementInterrupt(Action send, CancellationToken stop)
    {
        this.send = send;
        registration = stop.UnsafeRegister(static started => ((StatementInterrupt)started!).Start(), this);
    }

    public void Dispose()
    {
        lock (gate)
        {
            over = true;
            repeat?.Dispose();
        }

        registration.Dispose();
    }

    private void Start()
    {
        lock (gate)
        {
            if (!over)
            {
                send();
                repeat = new Timer(static started => ((StatementInterrupt)started!).Again(), this, Pause, Pause);
            }
        }
    }

    private void Again()
    {
        lock (gate)
        {
            if (!over)
            {
                send();
            }
        }
    }
}
