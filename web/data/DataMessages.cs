using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWeb.Operations;

internal sealed record DataCall(string Action, string CommandId, long? Actor, long Limit, JsonElement[] Values);
internal sealed record DataReply(bool Completed, string[] Rows);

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
