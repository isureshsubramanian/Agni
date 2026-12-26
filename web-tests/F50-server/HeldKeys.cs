namespace Agni.Web.Tests.Server;

internal sealed class HeldKeys : IWhoIsAsking
{
    private int _asked;

    public TaskCompletionSource Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Asked => Volatile.Read(ref _asked);

    public ValueTask<PersonSession?> FindSessionAsync(string sessionNumber, CancellationToken cancellationToken) => ValueTask.FromResult<PersonSession?>(null);

    public async ValueTask<ProgramKey?> FindKeyAsync(string key, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _asked);
        await Answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return null;
    }
}
