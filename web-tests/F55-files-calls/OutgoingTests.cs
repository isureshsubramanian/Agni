using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Web.Tests.FilesCalls;

internal static class OutgoingTests
{
    private const string Site = "https://rates.example.com:8443";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    [Test]
    private static async Task Only_listed_https_origins_receive_encoded_values(CancellationToken token)
    {
        int calls = 0;
        using var outgoing = new Outgoing([Site], TimeProvider.System, s_timeout, 1024, new CallHandler(async (request, stop) =>
        {
            calls++;
            Check.Equal("https://rates.example.com:8443/latest/a%2Fb%3F%23%25%5Cc?x%26y=%3F%3D%26%20%2B%23",
                request.RequestUri!.AbsoluteUri);
            Check.True(request.Headers.Authorization?.Scheme == "Bearer" &&
                request.Headers.Authorization.Parameter == "header-only", "Bearer header missing.");
            string content = await request.Content!.ReadAsStringAsync(stop).ConfigureAwait(false);
            Check.Equal("{\"product\":1}", content);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"rate\":2.0,\"more\":[1]}") };
        }));

        foreach (string site in new[] { "https://evil.example/", "http://rates.example.com:8443", "https://a@rates.example.com:8443",
            "https://rates.example.com.evil.example:8443", "https://rates.example.com", Site + "/latest", Site + "#",
            Site + "?", Site + "\\evil" })
        {
            await RefusedAsync(() => Ask(outgoing, HttpMethod.Get, token, site), "not listed").ConfigureAwait(false);
        }

        var secret = new OutgoingSecret("header-only");
        Check.Equal("(secret)", secret.ToString());
        Check.DoesNotContain("header-only", JsonSerializer.Serialize(secret));
        JsonElement answer = await outgoing.SendAsync(HttpMethod.Post, Site, ["latest", "a/b?#%\\c"],
            [new("x&y", "?=& +#")], secret, JsonSerializer.SerializeToElement(new { product = 1 }), token).ConfigureAwait(false);
        Check.Equal(2.0, answer.GetProperty("rate").GetDouble());
        Check.Equal(1, calls);
    }

    [Test]
    private static Task Special_purpose_addresses_are_refused(CancellationToken token)
    {
        foreach (string address in new[] { "169.254.169.254", "2852039166", "0xa9.0xfe.0xa9.0xfe", "0251.0376.0251.0376",
            "::ffff:a9fe:a9fe", "::ffff:8.8.8.8", "64:ff9b::a9fe:a9fe", "2002:a9fe:a9fe::1", "fd00:ec2::254",
            "127.1", "::1", "0", "10.0.0.1", "::", "100.64.0.1", "100.127.255.255", "172.31.0.1", "192.168.0.5",
            "198.19.0.0", "192.0.2.1", "192.0.0.9", "203.0.113.1", "224.0.0.1", "240.0.0.0", "2001:db8::1",
            "fe80::1", "ff00::1", "3fff:fff::1", "2001::1", "2606:4700::1111%1",
            "2001:0:4136:e378:8000:63bf:3fff:fdd2", "64:ff9b::8.8.8.8", "64:ff9b:1::a00:1", "::10.0.0.1", "2002:808:808::1",
            "192.88.99.1", "255.255.255.255", "fec0::1", "5f00::1" })
        {
            token.ThrowIfCancellationRequested();
            Check.True(!Outgoing.IsPublicAddress(IPAddress.Parse(address)), "Address was accepted: " + address);
        }

        foreach (string address in new[] { "8.8.8.8", "100.128.0.1", "2606:4700::1111" })
        {
            Check.True(Outgoing.IsPublicAddress(IPAddress.Parse(address)), "Public address was refused: " + address);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task The_connection_uses_the_address_that_was_checked(CancellationToken token)
    {
        int resolutions = 0;
        int connections = 0;
        IPAddress publicAddress = IPAddress.Parse("8.8.8.8");
        Task<IPAddress[]> Resolve(string host, CancellationToken stop)
        {
            Check.Equal("rates.example.com", host);
            Check.Equal(token, stop);
            return Task.FromResult(++resolutions == 1
                ? new[] { publicAddress }
                : new[] { publicAddress, IPAddress.Loopback });
        }

        ValueTask<Stream> Dial(IPAddress address, int port, CancellationToken stop)
        {
            connections++;
            Check.Equal(publicAddress, address);
            Check.Equal(8443, port);
            Check.True(stop.CanBeCanceled, "The dialer got no stop token.");
            return ValueTask.FromResult<Stream>(new MemoryStream());
        }

        var endpoint = new DnsEndPoint("rates.example.com", 8443);
        using var first = new OutgoingConnection(TimeProvider.System, TimeProvider.System.GetTimestamp(), s_timeout, token);
        await first.OpenAsync(endpoint, Resolve, Dial).ConfigureAwait(false);
        foreach (DnsEndPoint refused in new[] { endpoint, new DnsEndPoint("169.254.169.254", 8443) })
        {
            using var blocked = new OutgoingConnection(TimeProvider.System, TimeProvider.System.GetTimestamp(), s_timeout, token);
            await RefusedAsync(() => blocked.OpenAsync(refused, Resolve, Dial).AsTask(), "unusable address").ConfigureAwait(false);
        }

        Check.Equal(2, resolutions);
        Check.Equal(1, connections);

        using var outgoing = new Outgoing([Site], TimeProvider.System, s_timeout, 1024, (_, _) =>
        {
            resolutions++;
            return Task.FromResult(new[] { publicAddress, IPAddress.Loopback });
        }, (_, _, _) => throw new CheckFailedException("The handler dialed an address from a mixed DNS result."));
        await RefusedAsync(() => Ask(outgoing, HttpMethod.Get, token), "unusable address").ConfigureAwait(false);
        Check.Equal(3, resolutions);

        IPAddress silentAddress = IPAddress.Parse("9.9.9.9");
        var dialed = new List<IPAddress>();
        using var two = new Outgoing([Site], TimeProvider.System, TimeSpan.FromSeconds(1), 1024,
            (_, _) => Task.FromResult(new[] { silentAddress, publicAddress }), async (address, _, stop) =>
            {
                dialed.Add(address);
                if (address.Equals(silentAddress))
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, TimeProvider.System, stop).ConfigureAwait(false);
                }

                return new MemoryStream();
            });
        await RefusedAsync(() => Ask(two, HttpMethod.Post, token), "call failed").ConfigureAwait(false);
        Check.Equal(2, dialed.Count);

        var unanswered = new TaskCompletionSource<IPAddress[]>();
        for (int round = 0; round < 10; round++)
        {
            using var unresolved = new Outgoing([Site], TimeProvider.System, TimeSpan.FromMilliseconds(50), 1024,
                (_, _) => unanswered.Task, Dial);
            await RefusedAsync(() => Ask(unresolved, HttpMethod.Post, token), "timed out").ConfigureAwait(false);
        }

        foreach (bool answersTcp in new[] { false, true })
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            (Stream client, Stream server) = TlsTestStream.Pair();
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var slow = new Outgoing([Site], TimeProvider.System, s_timeout, 1024,
                (_, _) => Task.FromResult(new[] { publicAddress }), async (_, _, stop) =>
                {
                    started.TrySetResult();
                    if (answersTcp)
                    {
                        return client;
                    }

                    using CancellationTokenRegistration end = stop.Register(() => ended.TrySetResult());
                    await Task.Delay(Timeout.InfiniteTimeSpan, TimeProvider.System, stop).ConfigureAwait(false);
                    return client;
                });
            Task call = Ask(slow, HttpMethod.Post, stopped.Token);
            await started.Task.WaitAsync(token).ConfigureAwait(false);
            Task closed = answersTcp ? server.CopyToAsync(Stream.Null, token) : ended.Task;
            await stopped.CancelAsync().ConfigureAwait(false);
            await closed.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            try
            {
                await call.ConfigureAwait(false);
                Check.Fail("The cancelled call ended normally.");
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [Test]
    private static async Task Only_get_is_retried_once_with_a_cancellable_pause(CancellationToken token)
    {
        foreach (var row in new (HttpMethod Method, HttpStatusCode Status, bool Retry, bool Cancel)[]
        {
            (HttpMethod.Get, HttpStatusCode.ServiceUnavailable, true, false),
            (HttpMethod.Get, HttpStatusCode.ServiceUnavailable, true, true),
            (HttpMethod.Post, HttpStatusCode.ServiceUnavailable, false, false),
            (HttpMethod.Get, HttpStatusCode.Found, false, false),
        })
        {
            var clock = new ManualCallClock();
            using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token);
            int calls = 0;
            using var outgoing = new Outgoing([Site], clock, s_timeout, 1024, new CallHandler((_, _) =>
            {
                calls++;
                return Task.FromResult(new HttpResponseMessage(row.Status)
                {
                    Headers = { Location = new Uri("https://169.254.169.254/") },
                });
            }));

            Task request = Ask(outgoing, row.Method, stopped.Token);
            using ManualCallTimer deadline = await clock.NextAsync(token).ConfigureAwait(false);
            Check.Equal(s_timeout, deadline.DueTime);
            if (row.Retry)
            {
                using ManualCallTimer pause = await clock.NextAsync(token).ConfigureAwait(false);
                Check.True(pause.DueTime.TotalMilliseconds is >= 40 and <= 120, "Retry pause is out of range.");
                if (row.Cancel)
                {
                    await stopped.CancelAsync().ConfigureAwait(false);
                }
                else
                {
                    pause.Fire();
                }
            }

            if (row.Cancel)
            {
                try
                {
                    await request.ConfigureAwait(false);
                    Check.Fail("Expected caller cancellation.");
                }
                catch (OperationCanceledException error)
                {
                    Check.Equal(stopped.Token, error.CancellationToken);
                }
            }
            else
            {
                await RefusedAsync(() => request, "unsuccessful status").ConfigureAwait(false);
            }

            Check.Equal(row.Retry && !row.Cancel ? 2 : 1, calls);
        }
    }

    [Test]
    private static async Task Answers_are_bounded_and_errors_are_redacted(CancellationToken token)
    {
        foreach (string answer in new[] { "0123456789012345", "{", "throw", "reset" })
        {
            using var outgoing = new Outgoing([Site], TimeProvider.System, s_timeout, 8, new CallHandler((_, _) =>
            {
                if (answer == "throw")
                {
                    throw new HttpRequestException("header-only");
                }

                if (answer == "reset")
                {
                    throw new SocketException((int)SocketError.ConnectionReset);
                }

                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(answer))),
                };
                response.Content.Headers.ContentLength = null;
                return Task.FromResult(response);
            }));
            await RefusedAsync(() => Ask(outgoing, HttpMethod.Post, token),
                answer.Length > 8 ? "too large" : "call failed").ConfigureAwait(false);
        }

        var clock = new ManualCallClock();
        using var slow = new Outgoing([Site], clock, s_timeout, 8, new CallHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new InterruptedUpload("{"u8.ToArray())),
            })));
        Task request = Ask(slow, HttpMethod.Get, token);
        using ManualCallTimer deadline = await clock.NextAsync(token).ConfigureAwait(false);
        deadline.Fire();
        await RefusedAsync(() => request, "timed out").ConfigureAwait(false);
    }

    [Test]
    private static async Task Real_tls_keeps_hostname_validation_and_never_follows_a_redirect(CancellationToken token)
    {
        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        using ECDsa caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest("CN=F55 test authority", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using X509Certificate2 authority = caRequest.CreateSelfSigned(now.AddDays(-10), now.AddDays(10));

        foreach (var row in new (string Host, bool Expired, bool Trust, bool Redirect, bool Dropped)[]
        {
            ("rates.example.com", false, true, false, false),
            ("rates.example.com", false, true, true, false),
            ("rates.example.com", false, true, false, true),
            ("other.example.com", false, true, false, false),
            ("rates.example.com", true, true, false, false),
            ("rates.example.com", false, false, false, false),
        })
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=" + row.Host, key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(row.Host);
            request.CertificateExtensions.Add(names.Build());
            using X509Certificate2 publicCertificate = request.Create(authority, now.AddDays(-5),
                now.AddDays(row.Expired ? -1 : 1), RandomNumberGenerator.GetBytes(16));
            using X509Certificate2 withKey = publicCertificate.CopyWithPrivateKey(key);
            using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
            int dials = 0;
            bool accepted = row.Host == "rates.example.com" && !row.Expired && row.Trust;
            Task server = Task.CompletedTask;
            IPAddress publicAddress = IPAddress.Parse("8.8.8.8");
            using var outgoing = new Outgoing([Site], TimeProvider.System, s_timeout, 1024,
                (_, _) => Task.FromResult(new[] { publicAddress }), (address, port, _) =>
                {
                    Check.Equal(publicAddress, address);
                    Check.Equal(8443, port);
                    Check.Equal(1, ++dials, "connection attempts");
                    var pair = TlsTestStream.Pair();
                    server = ServeTlsAsync(pair.Server, certificate, accepted, row.Redirect, row.Dropped, token);
                    return ValueTask.FromResult(pair.Client);
                }, row.Trust ? authority : null);

            if (accepted && !row.Redirect && !row.Dropped)
            {
                JsonElement answer = await Ask(outgoing, HttpMethod.Get, token).ConfigureAwait(false);
                Check.Equal(2, answer.GetProperty("rate").GetInt32());
            }
            else
            {
                await RefusedAsync(() => Ask(outgoing, row.Dropped ? HttpMethod.Post : HttpMethod.Get, token),
                    row.Redirect ? "unsuccessful status" : "call failed").ConfigureAwait(false);
            }

            await server.WaitAsync(token).ConfigureAwait(false);
            Check.Equal(1, dials);
            if (accepted && !row.Redirect && !row.Dropped)
            {
                await CheckOneTransportAsync(authority, certificate, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task CheckOneTransportAsync(X509Certificate2 authority, X509Certificate2 certificate, CancellationToken token)
    {
        var clock = new MovableClock();
        int dials = 0;
        int instruments = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) => instruments += instrument.Meter.Name == "System.Net.Http" ? 1 : 0,
        };
        listener.Start();
        using var outgoing = new Outgoing([Site], clock, s_timeout, 1024,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") }), (_, _, _) =>
            {
                dials++;
                (Stream client, Stream server) = TlsTestStream.Pair();
                _ = ServeTlsAsync(server, certificate, clock.Moved == TimeSpan.Zero, false, false, token);
                return ValueTask.FromResult(client);
            }, authority);
        await Ask(outgoing, HttpMethod.Get, token).ConfigureAwait(false);
        int afterFirst = instruments;
        await Ask(outgoing, HttpMethod.Get, token).ConfigureAwait(false);
        await Ask(outgoing, HttpMethod.Get, token).ConfigureAwait(false);
        Check.Equal(3, dials, "connections");
        clock.Moved = TimeSpan.FromDays(3);
        await RefusedAsync(() => Ask(outgoing, HttpMethod.Get, token), "call failed").ConfigureAwait(false);
        Check.Equal(4, dials, "connections");
        Check.Equal(afterFirst, instruments, "metric instruments");
    }

    private static async Task ServeTlsAsync(Stream connection, X509Certificate2 certificate, bool accepted,
        bool redirect, bool dropped, CancellationToken token)
    {
        await using var tls = new SslStream(connection);
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, token)
                .ConfigureAwait(false);
            using var reader = new StreamReader(tls, leaveOpen: true);
            string? request = await reader.ReadLineAsync(token).ConfigureAwait(false);
            if (!accepted)
            {
                Check.True(request is null, "HTTP was sent after a rejected TLS certificate.");
                return;
            }

            string method = dropped ? "POST" : "GET";
            Check.Equal(method + " /latest HTTP/1.1", request);
            var headers = new List<string>();
            for (string? line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                !string.IsNullOrEmpty(line); line = await reader.ReadLineAsync(token).ConfigureAwait(false))
            {
                headers.Add(line);
            }

            Check.True(headers.Contains("Host: rates.example.com:8443", StringComparer.OrdinalIgnoreCase), "Host was replaced by an IP address.");
            Check.True(headers.Any(static header => header.StartsWith("Authorization: Bearer ", StringComparison.OrdinalIgnoreCase)),
                "The authorization header was missing.");
            Check.True(!headers.Any(static header => header.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)),
                "A cookie was sent.");
            if (!dropped)
            {
                ReadOnlyMemory<byte> bytes = redirect
                    ? "HTTP/1.1 302 Found\r\nLocation: https://rates.example.com:8443/other\r\nContent-Length: 0\r\n\r\n"u8.ToArray()
                    : "HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\n{\"rate\":2}"u8.ToArray();
                await tls.WriteAsync(bytes, token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (!accepted && error is IOException or AuthenticationException)
        {
        }
    }

    private static Task<JsonElement> Ask(Outgoing outgoing, HttpMethod method, CancellationToken token, string site = Site) =>
        outgoing.SendAsync(method, site, ["latest"], null, new OutgoingSecret("header-only"), null, token);

    private static async Task RefusedAsync(Func<Task> action, string message)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (OutgoingCallException error)
        {
            Check.Contains(message, error.Message);
            Check.DoesNotContain("header-only", error.ToString());
            Check.True(error.InnerException is null, "The transport exception escaped.");
            return;
        }

        Check.Fail("The outgoing call did not fail.");
    }
}
