using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWeb.Operations;

internal enum DataSignal : byte { Received, Stop }

internal sealed record DataCall(string Action, string CommandId, long? Actor, long Limit, JsonElement[] Values)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExpectsSignal { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuestProof { get; init; }

    internal static bool HasProof(string? proof) =>
        proof is { Length: > 0 and <= 4096 } && proof.All(static c => c is >= '!' and <= '~' and not ',');
}
internal sealed record DataReply(bool Completed, string[] Rows)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PolicyRefused { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(DataCall))]
[JsonSerializable(typeof(DataReply))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string))]
internal sealed partial class DataJson : JsonSerializerContext;
