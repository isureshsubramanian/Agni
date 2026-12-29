using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWatch;

[DebuggerDisplay(Secret.Removed)]
[JsonConverter(typeof(SecretValue.ValueJson))]
internal sealed class SecretValue
{
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Secret secret;

    public SecretValue(string value) => secret = new Secret(value);

    public string Reveal() => secret.Reveal();

    public override string ToString() => secret.ToString();

    public sealed class ValueJson : JsonConverter<SecretValue>
    {
        public override SecretValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("A secret cannot be read as JSON.");

        public override void Write(Utf8JsonWriter writer, SecretValue value, JsonSerializerOptions options) =>
            throw new NotSupportedException("A secret cannot be written as JSON.");
    }
}
