using System.IO.Pipelines;
using System.Net;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;

namespace AgniWeb.Front;

internal sealed class ConnectionGuard(Connections connections, Closings closings, TimeSpan longest, TimeProvider time)
{
    public const string SilentTag = "agniweb.silent";

    private const string NotTaken = "answer not taken";

    public int Open => connections.Open;

    public async Task RunAsync(ConnectionDelegate next, ConnectionContext context)
    {
        using ConnectionPlace? place = connections.Take(Visitor.Of((context.RemoteEndPoint as IPEndPoint)?.Address), out string limit);
        if (place is null)
        {
            End(context, limit);
            return;
        }

        context.Features.Set(place);
        context.Transport = new Line(context.Transport.Input, new AnswerWriter(context.Transport.Output, longest, time, () => End(context, NotTaken)));
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            if (!place.HasArrived)
            {
                context.Features.Get<IConnectionMetricsTagsFeature>()?.Tags.Add(new(SilentTag, true));
            }

            await FinishAsync(context).ConfigureAwait(false);
        }
    }

    private async Task FinishAsync(ConnectionContext context)
    {
        Task ended = context.DisposeAsync().AsTask();
        try
        {
            await ended.WaitAsync(longest, time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            End(context, NotTaken);
            await ended.ConfigureAwait(false);
        }
    }

    private void End(ConnectionContext context, string limit)
    {
        closings.Count(limit);
        context.Abort(new ConnectionAbortedException(limit));
    }

    private sealed record Line(PipeReader Input, PipeWriter Output) : IDuplexPipe;
}
