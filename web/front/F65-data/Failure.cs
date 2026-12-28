using System.Text.Json.Serialization;

namespace AgniWeb.Front;

internal sealed record Failure(int Status, string Title, string Request);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Failure))]
internal sealed partial class FailureJson : JsonSerializerContext;
