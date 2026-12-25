using System.ComponentModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace Agni.Web.Tests.Groundwork;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class WebLibraryProbe
{
    public static Task<string> Check()
    {
        return CheckWithTimeoutAsync(CancellationToken.None);
    }

    private static async Task<string> CheckWithTimeoutAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(static options => options.Listen(System.Net.IPAddress.Loopback, 0));
        await using WebApplication application = builder.Build();
        application.MapGet("/", static () => "Kestrel answered");
        await application.StartAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            using var client = new HttpClient();
            return await client.GetStringAsync(new Uri(application.Urls.Single()), timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            await application.StopAsync(timeout.Token).ConfigureAwait(false);
        }
    }
}
