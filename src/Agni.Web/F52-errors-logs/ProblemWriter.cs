using System.Buffers;
using System.Text.Json;

namespace Agni.Web;

public static class ProblemWriter
{
    public const string ContentType = "application/problem+json";
    public const int UnexpectedStatus = 500;

    public static ValueTask WriteAsync(Stream output, int status, string title, string type = "about:blank",
        string? detail = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? errors = null,
        CancellationToken cancellationToken = default) =>
        WriteCoreAsync(output, status, title, type, detail, errors, null, cancellationToken);

    public static ValueTask WriteUnexpectedAsync(Stream output, IWebLog log, string diagnosticReason,
        CancellationToken cancellationToken = default)
    {
        string number = Guid.NewGuid().ToString("N");
        log.UnexpectedFailure(number, diagnosticReason);
        return WriteCoreAsync(output, UnexpectedStatus, "Internal Server Error", "about:blank",
            null, null, number, cancellationToken);
    }

    private static ValueTask WriteCoreAsync(Stream output, int status, string title, string type, string? detail,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? errors, string? number, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("type", type);
            json.WriteString("title", title);
            json.WriteNumber("status", status);
            if (detail is not null)
            {
                json.WriteString("detail", detail);
            }

            if (errors is not null)
            {
                json.WriteStartObject("errors");
                foreach ((string field, IReadOnlyList<string> messages) in errors)
                {
                    json.WriteStartArray(field);
                    foreach (string message in messages)
                    {
                        json.WriteStringValue(message);
                    }

                    json.WriteEndArray();
                }

                json.WriteEndObject();
            }

            if (number is not null)
            {
                json.WriteString("number", number);
            }

            json.WriteEndObject();
        }

        return output.WriteAsync(buffer.WrittenMemory, cancellationToken);
    }
}
