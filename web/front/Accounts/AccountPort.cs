using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWeb.Front;

internal enum AccountOperation
{
    Ready = 1, Invitation, Enroll, Credential, SignIn, Find, SignOut, Devices, AddDevice, RemoveDevice, Sessions, EndAll, EndOther, CheckActive,
}

internal sealed record AccountCall(AccountOperation Operation)
{
    public long Person { get; init; }
    public string? Browser { get; init; }
    public byte[]? Fingerprint { get; init; }
    public byte[]? Invitation { get; init; }
    public string? Credential { get; init; }
    public StoredPasskey? Previous { get; init; }
    public StoredPasskey? Confirmation { get; init; }
    public string? Selection { get; init; }
    public StoredPasskey? Partner { get; init; }
    public StoredPasskey? PartnerPrevious { get; init; }
    public StoredPasskey? Verified { get; init; }
    public string? Token { get; init; }
    public long Device { get; init; }
    public override string ToString() => Operation.ToString();
}

internal sealed record SessionView(
    [property: JsonPropertyName("started")] long Started,
    [property: JsonPropertyName("current")] bool Current,
    [property: JsonPropertyName("selection")] string? Selection = null);

internal sealed record AccountResult(bool Success)
{
    public long Person { get; init; }
    public string? Name { get; init; }
    public string? Browser { get; init; }
    public byte[]? Ended { get; init; }
    public string? Token { get; init; }
    public bool NeedsTwo { get; init; }
    public StoredPasskey? Key { get; init; }
    public SessionView[]? Sessions { get; init; }
    public long[]? Numbers { get; init; }
    public override string ToString() => nameof(AccountResult);
}

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AccountCall))]
[JsonSerializable(typeof(AccountResult))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(SessionView[]))]
internal sealed partial class AccountJson : JsonSerializerContext;

internal sealed class AccountPort(DataChannel channel)
{
    internal async Task<AccountResult> AskAsync(AccountCall call, CancellationToken cancellationToken)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(call, AccountJson.Default.AccountCall);
        ReadOnlyMemory<byte> answer = await channel.ExchangeAsync(bytes, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize(answer.Span, AccountJson.Default.AccountResult) ?? throw new InvalidDataException();
    }

    internal async Task<bool> ReadyAsync(CancellationToken cancellationToken)
    {
        var reply = await AskAsync(new(AccountOperation.Ready), cancellationToken).ConfigureAwait(false);
        return reply.Success && reply.Name == channel.Provider.ToString();
    }
}
