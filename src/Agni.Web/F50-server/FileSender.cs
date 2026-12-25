using System.Buffers;

namespace Agni.Web;

internal static class FileSender
{
    public const int PartSize = 16_384;

    public const int SlowestAverageBytesPerSecond = 8_192;

    public static readonly TimeSpan NoProgress = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan LeastTotal = TimeSpan.FromSeconds(60);

    public static TimeSpan TotalFor(long length) => LeastTotal + TimeSpan.FromSeconds((double)length / SlowestAverageBytesPerSecond);

    public static Task SendAsync(FileStream file, long length, Stream answer, RequestTime time, TimeProvider clock) =>
        SendAsync(file.ReadAsync, length, answer, time, clock);

    public static async Task SendAsync(Func<Memory<byte>, CancellationToken, ValueTask<int>> read, long length, Stream answer, RequestTime time, TimeProvider clock)
    {
        TimeSpan total = TotalFor(length);
        long began = clock.GetTimestamp();
        time.EndAfter(NoProgress);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(PartSize);
        try
        {
            long left = length;
            while (left > 0)
            {
                int count = await read(buffer.AsMemory(0, (int)Math.Min(PartSize, left)), time.Token).ConfigureAwait(false);
                if (count == 0)
                {
                    throw new EndOfStreamException("The file became shorter while it was sent.");
                }

                await answer.WriteAsync(buffer.AsMemory(0, count), time.Token).ConfigureAwait(false);
                left -= count;
                TimeSpan rest = total - clock.GetElapsedTime(began);
                time.EndAfter(rest <= TimeSpan.Zero ? TimeSpan.Zero : rest < NoProgress ? rest : NoProgress);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
