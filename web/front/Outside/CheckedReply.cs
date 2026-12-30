using System.Net.Http.Headers;
using System.Text.Json;

namespace AgniWeb.Front;

internal static class CheckedReply
{
    private const int MaximumDepth = 64;

    internal static T? Read<T>(
        int status,
        string? contentType,
        ReadOnlyMemory<byte> bytes,
        int maximumBytes,
        Func<JsonElement, T?> project,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(project);
        cancellationToken.ThrowIfCancellationRequested();

        if (status is < 200 or > 299 || bytes.IsEmpty || bytes.Length > maximumBytes || !IsJson(contentType))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = MaximumDepth });
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }

        using (document)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            T? result = project(document.RootElement);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
    }

    internal static bool IsJson(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out MediaTypeHeaderValue? parsed)
            || !string.Equals(parsed.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return parsed.Parameters.Count == 0
            || (parsed.Parameters.Count == 1
                && string.Equals(parsed.CharSet?.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase));
    }
}
