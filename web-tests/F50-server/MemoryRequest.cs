using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Agni.Web.Tests.Server;

internal static class MemoryRequest
{
    public static DefaultHttpContext Make(string method, string raw, IPAddress? from = null, bool https = false, string body = "", string? type = null, params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Host = new HostString(RawClient.Site);
        context.Request.IsHttps = https;
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = raw;
        context.Connection.RemoteIpAddress = from ?? IPAddress.Loopback;
        foreach ((string name, string value) in headers)
        {
            context.Request.Headers.Append(name, value);
        }

        if (body.Length > 0)
        {
            context.Request.ContentType = type;
            byte[] data = Encoding.UTF8.GetBytes(body);
            context.Request.Body = new MemoryStream(data);
            context.Request.ContentLength = data.Length;
        }

        context.Response.Body = new MemoryStream();
        return context;
    }

    public static string Body(HttpContext context) => Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    public static async Task<bool> WaitUntil(Func<bool> condition, int milliseconds, CancellationToken cancellationToken)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > milliseconds)
            {
                return false;
            }

            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    public static async Task WaitUntil(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(5, cancellationToken).ConfigureAwait(false);
        }
    }
}
