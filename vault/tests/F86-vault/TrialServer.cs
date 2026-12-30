using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Vault.Tests;

internal sealed class TrialServer : IAsyncDisposable
{
    private static readonly string[] Policies = ["check"];
    private readonly DirectoryInfo folder;
    private readonly Process server = new();
    private readonly X509Certificate2 issuer;
    private readonly HttpClient admin;
    private bool started;

    internal TrialServer()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = new CertificateRequest("CN=Agni trial only", key, HashAlgorithmName.SHA256);
        root.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        root.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        issuer = root.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddHours(1));
        admin = Client(issuer);
        folder = Directory.CreateTempSubdirectory("agni-test-vault-");
    }

    internal Uri Address => admin.BaseAddress!;
    internal string Trust => Convert.ToBase64String(issuer.RawData);

    internal X509Certificate2 Certificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var leaf = request.Create(issuer, DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddMinutes(30), RandomNumberGenerator.GetBytes(16));
        return leaf.CopyWithPrivateKey(key);
    }

    internal static HttpClient Client(X509Certificate2 root)
    {
        var handler = ServiceCheck.Transport();
        handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { root },
            RevocationMode = X509RevocationMode.NoCheck,
        };
        return new HttpClient(handler);
    }

    internal async Task<string> StartAsync(string executable, CancellationToken cancellationToken)
    {
        string certificate = Path.Combine(folder.FullName, "loopback.pfx");
        using var leaf = Certificate();
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        await File.WriteAllBytesAsync(certificate, leaf.Export(X509ContentType.Pfx, password), cancellationToken)
            .ConfigureAwait(false);
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = folder.FullName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        info.Environment.Clear();
        info.Environment["HOME"] = folder.FullName;
        info.Environment["TMPDIR"] = folder.FullName;
        info.Environment["Stashr__Storage"] = "InMemory";
        info.Environment["Stashr__DevMode"] = "false";
        info.Environment["Kestrel__Endpoints__Local__Url"] = "https://127.0.0.1:0";
        info.Environment["Kestrel__Endpoints__Local__Certificate__Path"] = certificate;
        info.Environment["Kestrel__Endpoints__Local__Certificate__Password"] = password;
        info.Environment["Logging__LogLevel__Default"] = "Warning";
        info.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        server.StartInfo = info;
        started = server.Start();
        server.BeginErrorReadLine();
        const string prefix = "Now listening on: https://127.0.0.1:";
        while (await server.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Trim().StartsWith(prefix, StringComparison.Ordinal)
                && ushort.TryParse(line.Trim().AsSpan(prefix.Length), out ushort port) && port > 0)
            {
                admin.BaseAddress = new UriBuilder("https", "127.0.0.1", port).Uri;
                break;
            }
        }

        Check.True(admin.BaseAddress is not null, "disposable Stashr started on loopback");
        var init = await PostAsync("sys/init", new { }, cancellationToken).ConfigureAwait(false);
        string root = init.GetProperty("root_token").GetString()!;
        admin.DefaultRequestHeaders.Add("X-Vault-Token", root);
        await AllowAsync(true, cancellationToken).ConfigureAwait(false);
        var role = await PostAsync("auth/approle/role/check", new
        {
            token_policies = Policies, token_ttl = 120, secret_id_num_uses = 1, secret_id_ttl = 60,
        }, cancellationToken).ConfigureAwait(false);
        var identity = await PostAsync("auth/approle/role/check/secret-id", new { }, cancellationToken).ConfigureAwait(false);
        admin.DefaultRequestHeaders.Remove("X-Vault-Token");
        var login = await PostAsync("auth/approle/login", new
        {
            role_id = role.GetProperty("data").GetProperty("role_id"),
            secret_id = identity.GetProperty("data").GetProperty("secret_id"),
        }, cancellationToken).ConfigureAwait(false);
        admin.DefaultRequestHeaders.Add("X-Vault-Token", root);
        return login.GetProperty("auth").GetProperty("client_token").GetString()!;
    }

    internal Task AllowAsync(bool allow, CancellationToken cancellationToken) =>
        PostAsync("sys/policy/check", new
        {
            rules = new[] { new { path = "secret/data/trial/service", capabilities = new[] { allow ? "read" : "deny" } } },
        }, cancellationToken);

    internal Task RotateAsync(string token, CancellationToken cancellationToken) =>
        PostAsync("secret/data/trial/service", new { data = new { token } }, cancellationToken);

    private async Task<JsonElement> PostAsync(string route, object data, CancellationToken cancellationToken)
    {
        using var response = await admin.PostAsJsonAsync("v1/" + route, data, cancellationToken).ConfigureAwait(false);
        Check.True(response.IsSuccessStatusCode, $"trial setup {route} returned {(int)response.StatusCode}");
        return response.StatusCode == HttpStatusCode.NoContent ? default :
            await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false);
    }

    internal async Task StopAsync(CancellationToken cancellationToken)
    {
        if (started && !server.HasExited)
        {
            server.Kill();
            await server.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        admin.Dispose();
        issuer.Dispose();
        server.Dispose();
        folder.Delete(recursive: true);
    }
}
