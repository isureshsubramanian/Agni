using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWeb.Front;

internal enum ServiceVerb { Ready = 1, Upload, Read, Remove, Prepare, Submit, Call }

internal sealed record ServiceRoute(string Name, ServiceVerb Verb, SiteAddress Address, int MaximumReply);

internal sealed record ServiceMessage(string Review, ServiceVerb Verb, string Name, string Actor, long Person, string? Value)
{
    private const int MetadataLimit = 8192;
    internal const int BodyLimit = Frame.Most - TaggedFrame.TagBytes - sizeof(int) - MetadataLimit;
    internal const int NumberLimit = 2731;
    internal const int RouteLimit = 4096;

    public override string ToString() => Verb.ToString();

    internal static bool IsNumber(string? value) => value is { Length: > 0 and <= NumberLimit }
        && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal bool Valid(int size) => size is >= 0 and <= BodyLimit && SiteCheck.IsFieldName(Name)
        && (Verb == ServiceVerb.Ready ? Actor.Length == 0 && Person == 0 && size == 0 && Value is null
            : Actor.Length > 0 && Person > 0 && Verb switch
            {
                ServiceVerb.Call => Value is { Length: > 0 and <= RouteLimit },
                ServiceVerb.Prepare => size == 0 && Value is null,
                ServiceVerb.Submit => IsNumber(Value),
                ServiceVerb.Upload => size > 0 && Value is null,
                ServiceVerb.Read or ServiceVerb.Remove => size == 0 && StoredName.Valid(Value),
                _ => false,
            });

    internal byte[] Pack(ReadOnlyMemory<byte> body)
    {
        byte[] metadata = JsonSerializer.SerializeToUtf8Bytes(this, ServiceJson.Default.ServiceMessage);
        if (metadata.Length > MetadataLimit || !Valid(body.Length))
        {
            throw new InvalidDataException();
        }

        byte[] packet = new byte[sizeof(int) + metadata.Length + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packet, metadata.Length);
        metadata.CopyTo(packet, sizeof(int));
        body.Span.CopyTo(packet.AsSpan(sizeof(int) + metadata.Length));
        return packet;
    }

    internal static (ServiceMessage? Message, ReadOnlyMemory<byte> Body) Read(ReadOnlyMemory<byte> packet)
    {
        if (packet.Length >= sizeof(int)
            && BinaryPrimitives.ReadInt32LittleEndian(packet.Span) is > 0 and <= MetadataLimit and var length
            && length <= packet.Length - sizeof(int))
        {
            var body = packet[(sizeof(int) + length)..];
            try
            {
                var message = JsonSerializer.Deserialize(packet.Span.Slice(sizeof(int), length), ServiceJson.Default.ServiceMessage);
                if (message?.Valid(body.Length) == true)
                {
                    return (message, body);
                }
            }
            catch (JsonException)
            {
                return default;
            }
        }

        return default;
    }
}

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(ServiceMessage))]
internal sealed partial class ServiceJson : JsonSerializerContext;
