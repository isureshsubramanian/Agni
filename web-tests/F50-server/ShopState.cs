namespace Agni.Web.Tests.Server;

internal sealed class ShopState : IDisposable
{
    private int _keeperTotal;
    private int _stopped;

    public TaskCompletionSource Hold { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public SemaphoreSlim Keeper { get; } = new(1, 1);

    public int KeeperTotal => Volatile.Read(ref _keeperTotal);

    public int Stopped => Volatile.Read(ref _stopped);

    public string? LastUpload { get; set; }

    public Action? FreeUpload { get; private set; }

    public void BlockUpload(string path)
    {
        LastUpload = path;
        if (OperatingSystem.IsWindows())
        {
            var open = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            FreeUpload = open.Dispose;
            return;
        }

        File.Delete(path);
        Directory.CreateDirectory(path);
        FreeUpload = () =>
        {
            Directory.Delete(path);
            File.WriteAllText(path, "photo");
        };
    }

    public void CountKeeper() => Interlocked.Increment(ref _keeperTotal);

    public void CountStopped() => Interlocked.Increment(ref _stopped);

    public void Dispose() => Keeper.Dispose();
}
