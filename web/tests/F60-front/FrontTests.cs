using Agni.TestRunner;

namespace AgniWeb.Tests.Front;

internal static class FrontTests
{
    [Test]
    private static async Task A_request_goes_the_whole_way(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        Check.Equal((200, """{"greeting":"hello"}"""), await site.SendAsync("GET", "/hello", null, null, cancellationToken));
        Check.Equal((200, """{"title":"a","count":3}"""), await site.SendAsync("POST", "/echo", "ann", """{"title":"a","count":3}""", cancellationToken));
        Check.Equal(401, (await site.SendAsync("POST", "/echo", null, "{}", cancellationToken)).Status);
        Check.Equal(403, (await site.SendAsync("GET", "/staff", "ann", null, cancellationToken)).Status);
        Check.Equal(200, (await site.SendAsync("GET", "/staff", "sue", null, cancellationToken)).Status);
        Check.Equal(500, (await site.SendAsync("GET", "/end", null, null, cancellationToken)).Status);
        Check.Equal(200, (await site.SendAsync("GET", "/hello", null, null, cancellationToken)).Status);
    }
}
