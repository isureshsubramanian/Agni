using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Identity;

namespace AgniWeb.Front;

internal sealed record StoredPasskey(long Person, string CredentialId, string Data)
{
    private const int MaximumData = 128 * 1024;

    public override string ToString() => nameof(StoredPasskey);

    internal static StoredPasskey? Save(long person, UserPasskeyInfo key)
    {
        PasskeyData data = new(person, key.CredentialId, key.PublicKey, key.CreatedAt, key.SignCount,
            key.Transports, key.IsUserVerified, key.IsBackupEligible, key.IsBackedUp,
            key.AttestationObject, key.ClientDataJson, key.Aaguid);
        if (!data.Valid())
        {
            return null;
        }

        string json = JsonSerializer.Serialize(data, PasskeyJson.Default.PasskeyData);
        return json.Length <= MaximumData ? new(person, Base64Url.EncodeToString(key.CredentialId), json) : null;
    }

    internal UserPasskeyInfo? Restore()
    {
        if (Person <= 0 || Data is not { Length: > 0 and <= MaximumData })
        {
            return null;
        }

        try
        {
            PasskeyData? data = JsonSerializer.Deserialize(Data, PasskeyJson.Default.PasskeyData);
            if (data is null || !data.Valid() || data.Person != Person || Base64Url.EncodeToString(data.CredentialId) != CredentialId)
            {
                return null;
            }

            return new UserPasskeyInfo(data.CredentialId, data.PublicKey, data.CreatedAt, data.SignCount,
                data.Transports, data.IsUserVerified, data.IsBackupEligible, data.IsBackedUp,
                data.AttestationObject, data.ClientDataJson) { Aaguid = data.Aaguid };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record PasskeyData(long Person, byte[] CredentialId, byte[] PublicKey, DateTimeOffset CreatedAt,
    uint SignCount, string[]? Transports, bool IsUserVerified, bool IsBackupEligible, bool IsBackedUp,
    byte[] AttestationObject, byte[] ClientDataJson, byte[]? Aaguid)
{
    internal bool Valid() => Person > 0 && CredentialId.Length is > 0 and <= 1023 && PublicKey.Length > 0
        && CreatedAt != default && IsUserVerified && (!IsBackedUp || IsBackupEligible)
        && AttestationObject.Length > 0 && ClientDataJson.Length > 0 && Aaguid is null or { Length: 16 }
        && Transports?.Any(string.IsNullOrWhiteSpace) != true;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(PasskeyData))]
internal sealed partial class PasskeyJson : JsonSerializerContext;
