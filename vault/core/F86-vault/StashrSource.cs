using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Agni.Vault;

internal sealed class StashrSource(Uri vault, string entry, string readToken, HttpClient client) : ICredentialSource
{
    private static readonly SearchValues<char> TokenCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~+/");

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly string identity = readToken;
    private readonly Uri address = new(vault, "/v1/secret/data/" + entry);

    public async Task<bool> AuthorizeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var read = new HttpRequestMessage(HttpMethod.Get, address);
        read.Headers.Add("X-Vault-Token", identity);
        read.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await client.SendAsync(read, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK
            || !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            await response.Content.LoadIntoBufferAsync(16384, cancellationToken).ConfigureAwait(false);
            using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body,
                new() { AllowDuplicateProperties = false, MaxDepth = 6 }, cancellationToken).ConfigureAwait(false);
            if (Token(document.RootElement) is not { } token)
            {
                return false;
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? Token(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var envelope)
            || envelope.ValueKind != JsonValueKind.Object || !envelope.TryGetProperty("metadata", out var metadata)
            || metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty("version", out var version)
            || version.ValueKind != JsonValueKind.Number || !version.TryGetInt64(out long number) || number < 1
            || !metadata.TryGetProperty("deleted", out var deleted) || deleted.ValueKind != JsonValueKind.False
            || !metadata.TryGetProperty("destroyed", out var destroyed) || destroyed.ValueKind != JsonValueKind.False
            || !envelope.TryGetProperty("data", out var values) || values.ValueKind != JsonValueKind.Object
            || !values.TryGetProperty("token", out var field) || field.ValueKind != JsonValueKind.String
            || field.GetString() is not { Length: > 0 and <= 4096 } token)
        {
            return null;
        }

        ReadOnlySpan<char> text = token.AsSpan().TrimEnd('=');
        return !text.IsEmpty && !text.ContainsAnyExcept(TokenCharacters) ? token : null;
    }

    public void Dispose() => client.Dispose();
}
