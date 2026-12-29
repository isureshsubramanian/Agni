using System.Text.Json;
using System.Text.Json.Serialization;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed record ReadNotice(string RulesId, IReadOnlyDictionary<string, string> Commands);

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(ReadNotice))]
internal sealed partial class ReadJson : JsonSerializerContext;

public sealed class ReviewedReadHost(string savedDatabase, IReadOnlyList<string> reviewedContracts,
    Stream readiness, Func<CancellationToken, Task<Stream>> connectAsync)
{
    public Task<int> RunAsync(Stream starter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(starter);
        return Front.Program.StartAsync(starter, OpenAsync, cancellationToken);
    }

    internal async Task<LocalOperations?> OpenAsync(ApprovedActions approved, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (readiness is null || connectAsync is null
            || CommandCatalog.Read(approved, savedDatabase, reviewedContracts, cancellationToken) is not { } catalog)
        {
            return null;
        }

        ReadNotice? ready;
        try
        {
            byte[] frame = await Frame.ReadAsync(readiness, Frame.Most, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            ready = JsonSerializer.Deserialize(frame, ReadJson.Default.ReadNotice);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException or JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (ready?.RulesId != approved.RulesId || ready.Commands is null
            || ready.Commands.Count != catalog.Ids.Count
            || ready.Commands.Any(pair => !catalog.Ids.TryGetValue(pair.Key, out string? id) || id != pair.Value))
        {
            return null;
        }

        return new LocalOperations(catalog.Provider, catalog.Ids, connectAsync);
    }
}
