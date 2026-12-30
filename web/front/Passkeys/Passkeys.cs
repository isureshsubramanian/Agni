using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace AgniWeb.Front;

internal sealed record PasskeyOptions(string OptionsJson, string State)
{
    public override string ToString() => nameof(PasskeyOptions);
}

internal sealed class Passkeys
{
    private const int MaximumJson = 64 * 1024;
    private readonly string host;
    private readonly string origin;
    private readonly IOptions<IdentityPasskeyOptions> options;

    public Passkeys(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        host = "localhost:" + port.ToString(CultureInfo.InvariantCulture);
        origin = port == 443 ? "https://localhost" : "https://" + host;
        options = Options.Create(new IdentityPasskeyOptions
        {
            ServerDomain = "localhost",
            UserVerificationRequirement = "required",
            ResidentKeyRequirement = "required",
            AttestationConveyancePreference = "none",
            ValidateOrigin = check => ValueTask.FromResult(!check.CrossOrigin && check.Origin == origin
                && (check.TopOrigin is null || check.TopOrigin == origin) && IsSite(check.HttpContext)),
        });
    }

    internal bool IsSite(HttpContext context)
    {
        IHeaderDictionary headers = context.Request.Headers;
        return context.Request.IsHttps && headers.Host.Count == 1
            && (string.Equals(headers.Host[0], host, StringComparison.OrdinalIgnoreCase)
                || host == "localhost:443" && string.Equals(headers.Host[0], "localhost", StringComparison.OrdinalIgnoreCase))
            && headers.Origin.Count == 1 && headers.Origin[0] == origin;
    }

    public Task<PasskeyOptions> BeginRegistrationAsync(HttpContext context, long person, string name, CancellationToken cancellationToken) =>
        BeginRegistrationAsync(context, person, name, [], cancellationToken);

    public async Task<PasskeyOptions> BeginRegistrationAsync(HttpContext context, long person, string name,
        IReadOnlyList<StoredPasskey> existing, CancellationToken cancellationToken)
    {
        CheckStart(context, cancellationToken);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(person);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string account = person.ToString(CultureInfo.InvariantCulture);
        List<UserPasskeyInfo> keys = [];
        foreach (StoredPasskey stored in existing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stored.Person != person || stored.Restore() is not { } key)
            {
                throw new InvalidDataException("The existing passkey could not be read.");
            }

            keys.Add(key);
        }

        using PasskeyUsers users = new(context.RequestServices, account, keys, cancellationToken);
        PasskeyHandler<string> handler = new(users, options);
        PasskeyUserEntity user = new() { Id = account, Name = name, DisplayName = name };
        PasskeyCreationOptionsResult result = await handler.MakeCreationOptionsAsync(user, context).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return CheckedOptions(result.CreationOptionsJson, result.AttestationState);
    }

    public async Task<StoredPasskey?> CompleteRegistrationAsync(HttpContext context, long person, string state,
        string credentialJson, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (person <= 0 || !IsSite(context) || state is not { Length: > 0 and <= MaximumJson }
            || CredentialId(credentialJson) is not { } id)
        {
            return null;
        }

        using PasskeyUsers users = new(context.RequestServices, null, [], cancellationToken);
        PasskeyHandler<string> handler = new(users, options);
        PasskeyAttestationResult result = await handler.PerformAttestationAsync(new()
        {
            HttpContext = context,
            AttestationState = state,
            CredentialJson = credentialJson,
        }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result.Succeeded && result.UserEntity.Id == person.ToString(CultureInfo.InvariantCulture)
            && Base64Url.EncodeToString(result.Passkey.CredentialId) == id
            ? StoredPasskey.Save(person, result.Passkey) : null;
    }

    public async Task<PasskeyOptions> BeginSignInAsync(HttpContext context, CancellationToken cancellationToken)
    {
        CheckStart(context, cancellationToken);
        using PasskeyUsers users = new(context.RequestServices, null, [], cancellationToken);
        PasskeyHandler<string> handler = new(users, options);
        PasskeyRequestOptionsResult result = await handler.MakeRequestOptionsAsync(null, context).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return CheckedOptions(result.RequestOptionsJson, result.AssertionState);
    }

    public async Task<StoredPasskey?> CompleteSignInAsync(HttpContext context, StoredPasskey key, string state,
        string credentialJson, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSite(context) || state is not { Length: > 0 and <= MaximumJson }
            || CredentialId(credentialJson) is not { } id || id != key.CredentialId || key.Restore() is not { } info)
        {
            return null;
        }

        string account = key.Person.ToString(CultureInfo.InvariantCulture);
        using PasskeyUsers users = new(context.RequestServices, account, [info], cancellationToken);
        PasskeyHandler<string> handler = new(users, options);
        PasskeyAssertionResult<string> result = await handler.PerformAssertionAsync(new()
        {
            HttpContext = context,
            AssertionState = state,
            CredentialJson = credentialJson,
        }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result.Succeeded && result.User == account && Base64Url.EncodeToString(result.Passkey.CredentialId) == id
            ? StoredPasskey.Save(key.Person, result.Passkey) : null;
    }

    public static string? CredentialId(string credentialJson)
    {
        if (credentialJson is not { Length: > 0 and <= MaximumJson })
        {
            return null;
        }

        try
        {
            JsonElement credential = JsonElement.Parse(credentialJson, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (credential.ValueKind != JsonValueKind.Object || !credential.TryGetProperty("id", out JsonElement value)
                || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 1364 } id
                || (credential.TryGetProperty("rawId", out JsonElement raw) && !raw.ValueEquals(id)))
            {
                return null;
            }

            Span<byte> decoded = stackalloc byte[1023];
            return Base64Url.TryDecodeFromChars(id, decoded, out int length) && length > 0
                && Base64Url.EncodeToString(decoded[..length]) == id ? id : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static PasskeyOptions CheckedOptions(string json, string? state) =>
        state is { Length: > 0 and <= MaximumJson } ? new(json, state)
        : throw new InvalidOperationException("The passkey challenge is unavailable.");

    private void CheckStart(HttpContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSite(context))
        {
            throw new InvalidOperationException("Passkeys require the configured HTTPS site.");
        }
    }
}
