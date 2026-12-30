using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWeb.Front;

internal sealed record ReadNotice(string RulesId, IReadOnlyDictionary<string, string> Commands)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanStop { get; init; }

    internal static async Task<ReadNotice?> ReadAsync(Stream input, ApprovedActions approved, CancellationToken cancellationToken)
    {
        try
        {
            byte[] frame = await Frame.ReadAsync(input, Frame.Most, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            ReadNotice? ready = JsonSerializer.Deserialize(frame, ReadJson.Default.ReadNotice);
            cancellationToken.ThrowIfCancellationRequested();
            return ready?.RulesId == approved.RulesId && ready.Commands is not null ? ready : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException or JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(ReadNotice))]
internal sealed partial class ReadJson : JsonSerializerContext;
