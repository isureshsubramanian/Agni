using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWatch;

[JsonConverter(typeof(Secret.SecretJson))]
public sealed class Secret
{
    internal const string Removed = "[removed]";
    private readonly string value;

    public Secret(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        this.value = value;
    }

    public string Reveal() => value;

    public override string ToString() => Removed;

    public sealed class SecretJson : JsonConverter<Secret>
    {
        public override Secret Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("A secret cannot be read as JSON.");

        public override void Write(Utf8JsonWriter writer, Secret value, JsonSerializerOptions options) =>
            throw new NotSupportedException("A secret cannot be written as JSON.");
    }
}
