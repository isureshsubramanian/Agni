using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace AgniWeb.Front;

internal static class RequestCheck
{
    public static void SetUp(KestrelServerOptions options, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.AddServerHeader = false;
        options.ConfigureEndpointDefaults(static listen => listen.Protocols = HttpProtocols.Http1);
    }

    public static Refusal? Judge(HttpContext context, int port) => null;
}
