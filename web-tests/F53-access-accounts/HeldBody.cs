using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Agni.Web.Tests.Accounts;

internal sealed class HeldBody : HttpContent
{
    private readonly byte[] _data;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public HeldBody(string text)
    {
        _data = Encoding.UTF8.GetBytes(text);
        Headers.ContentType = new MediaTypeHeaderValue("application/json", "utf-8");
    }

    public Task Started => _started.Task;

    public void Finish() => _finish.TrySetResult();

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        await stream.WriteAsync(_data.AsMemory(0, 5)).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
        _started.TrySetResult();
        await _finish.Task.ConfigureAwait(false);
        await stream.WriteAsync(_data.AsMemory(5)).ConfigureAwait(false);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _data.Length;
        return true;
    }
}
