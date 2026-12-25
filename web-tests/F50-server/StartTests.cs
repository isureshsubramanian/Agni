using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Agni.TestRunner;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Agni.Web.Tests.Server;

internal static partial class StartTests
{
    private const string Fine = "{\"item_id\":1,\"quantity\":2,\"deliver_on\":\"2027-03-01\"}";

    [Test]
    private static async Task Only_listed_sites_proxies_and_https_are_served(CancellationToken cancellationToken)
    {
        var cases = new CaseList();
        await using (ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false))
        {
            RawAnswer answer = await site.Raw(RawClient.Request("GET", "/items", host: "evil.example"), cancellationToken: cancellationToken).ConfigureAwait(false);
            cases.Is("S3", "a wrong site name", answer.Code == 400 && answer.Text.Contains("wrong-site", StringComparison.Ordinal), answer);
            answer = await site.Get("/items", "X-Forwarded-Host: evil.example\r\nX-Forwarded-For: 9.9.9.9\r\nForwarded: for=1.1.1.1\r\nX-Forwarded-Proto: https\r\n").ConfigureAwait(false);
            cases.Is("S4", "forwarding headers are ignored", answer.Code == 200, answer);
            foreach ((string what, IPAddress from, bool https, int status) in new[]
            {
                ("plain from the network", IPAddress.Parse("203.0.113.5"), false, 400),
                ("https from the network", IPAddress.Parse("203.0.113.5"), true, 200),
                ("plain from this computer over IPv6", IPAddress.IPv6Loopback, false, 200),
            })
            {
                HttpContext context = MemoryRequest.Make("GET", "/items", from, https);
                await site.Server.HandleAsync(context).ConfigureAwait(false);
                cases.Is("S5", what, context.Response.StatusCode == status, context.Response.StatusCode + " " + MemoryRequest.Body(context));
            }
        }

        await using (ShopSite behind = await ShopSite.StartShopAsync(cancellationToken, new SiteChoices(Proxies: [IPAddress.Parse("10.0.0.1")])).ConfigureAwait(false))
        {
            HttpContext context = MemoryRequest.Make("GET", "/items", IPAddress.Parse("10.0.0.1"), headers: ("X-Forwarded-For", "198.51.100.7"));
            await behind.Server.HandleAsync(context).ConfigureAwait(false);
            cases.Is("S5", "plain from a listed proxy", context.Response.StatusCode == 200, context.Response.StatusCode);
            context = MemoryRequest.Make("GET", "/items", IPAddress.Parse("10.0.0.2"));
            await behind.Server.HandleAsync(context).ConfigureAwait(false);
            cases.Is("S5", "plain from a proxy not listed", context.Response.StatusCode == 400, context.Response.StatusCode);
        }

        cases.Is("S4", "a forged header does not make new visitors", await LastOfManyAsync([], cancellationToken).ConfigureAwait(false) == 429);
        cases.Is("S4", "a listed proxy names the visitor", await LastOfManyAsync([IPAddress.Loopback], cancellationToken).ConfigureAwait(false) == 200);
        using X509Certificate2 certificate = MakeCertificate();
        var secure = new SiteChoices(Endpoints: [new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0), certificate), new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0))]);
        await using (ShopSite site = await ShopSite.StartShopAsync(cancellationToken, secure).ConfigureAwait(false))
        {
            using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = static (_, _, _, _) => true };
            using var client = new HttpClient(handler);
            foreach (Version version in new[] { HttpVersion.Version11, HttpVersion.Version20 })
            {
                using var message = new HttpRequestMessage(HttpMethod.Get, "https://127.0.0.1:" + site.Port + "/items") { Version = version, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                message.Headers.Host = RawClient.Site;
                using HttpResponseMessage answer = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
                cases.Is("S6", "https " + version, (int)answer.StatusCode == 200 && answer.Version == version && !answer.Headers.Contains("Alt-Svc"), answer.StatusCode + " " + answer.Version);
            }
        }

        cases.Done();
    }

    [Test]
    private static async Task Stop_under_load_and_the_same_answers_in_memory(CancellationToken cancellationToken)
    {
        var cases = new CaseList();
        await using (ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false))
        {
            Task<RawAnswer>[] held = [.. Enumerable.Range(0, 30).Select(_ => site.Get("/hold"))];
            await MemoryRequest.WaitUntil(() => site.Server.Layer.Running == 30, cancellationToken).ConfigureAwait(false);
            Task stopping = site.Server.StopAsync(cancellationToken);
            site.State.Hold.TrySetResult();
            await stopping.ConfigureAwait(false);
            RawAnswer[] all = await Task.WhenAll(held).ConfigureAwait(false);
            cases.Is("S7", "a stop under load lets requests finish", all.All(static answer => answer.Code == 200), string.Join(",", all.Select(static answer => answer.Code)));
        }

        await using (ShopSite site = await ShopSite.StartShopAsync(cancellationToken).ConfigureAwait(false))
        {
            var list = new (string Method, string Address, string Type, string Body)[]
            {
                ("GET", "/items", "", ""), ("GET", "/items/7", "", ""), ("GET", "/items/0", "", ""), ("GET", "/Items", "", ""), ("GET", "/me", "", ""),
                ("POST", "/orders", "application/json", Fine), ("POST", "/orders", "application/json", "{}"), ("POST", "/orders", "text/plain", "x"),
                ("GET", "/fail/divide", "", ""), ("GET", "/a/%2e%2e/b", "", ""), ("HEAD", "/items", "", ""), ("OPTIONS", "/items", "", ""), ("GET", "/find?n=1&n=2", "", ""),
            };
            foreach ((string method, string address, string type, string body) in list)
            {
                RawAnswer real = await site.Raw(RawClient.Request(method, address, body: body, type: type.Length == 0 ? null : type), 4000, cancellationToken).ConfigureAwait(false);
                HttpContext context = MemoryRequest.Make(method, address, body: body, type: type.Length == 0 ? null : type);
                await site.Server.HandleAsync(context).ConfigureAwait(false);
                string inMemory = Number().Replace(MemoryRequest.Body(context), string.Empty);
                string throughKestrel = Number().Replace(real.Body, string.Empty);
                cases.Is("S8", method + " " + address, context.Response.StatusCode == real.Code && inMemory == throughKestrel, real.Code + " " + context.Response.StatusCode + " " + inMemory);
            }
        }

        cases.Done();
    }

    private static async Task<int> LastOfManyAsync(IReadOnlyList<IPAddress> proxies, CancellationToken cancellationToken)
    {
        await using ShopSite site = await ShopSite.StartShopAsync(cancellationToken, new SiteChoices(Proxies: proxies)).ConfigureAwait(false);
        using var client = new HttpClient();
        int last = 0;
        for (int at = 0; at < 301; at++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + site.Port + "/items");
            message.Headers.Host = RawClient.Site;
            message.Headers.Add("X-Forwarded-For", "6.6.6.6, 10.1." + (at / 250) + "." + (at % 250));
            using HttpResponseMessage answer = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            last = (int)answer.StatusCode;
        }

        return last;
    }

    private static X509Certificate2 MakeCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=shop.example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(RawClient.Site);
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    [GeneratedRegex("\"number\":\"\\w+\"")]
    private static partial Regex Number();
}
