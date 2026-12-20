using System.Text;
using System.Text.Json;

namespace Agni.Lock;

public sealed record ModelRequest(string Purpose, IReadOnlyList<string> Texts, string ReplyShape);

public interface IModelConnection
{
    string Name { get; }

    Task<string> AskAsync(ModelRequest request, CancellationToken cancellationToken);
}

public sealed record ModelCallResult(string Reply, IReadOnlyList<string> Problems)
{
    public bool Ok => Problems.Count == 0;
}

public sealed class ModelConnectionException : IOException
{
    public ModelConnectionException()
    {
    }

    public ModelConnectionException(string message)
        : base(message)
    {
    }

    public ModelConnectionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class ModelRequestJson
{
    public static byte[] SerializeUtf8(ModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Purpose is null)
        {
            throw new ArgumentException("The request purpose cannot be null.", nameof(request));
        }

        if (request.Texts is null)
        {
            throw new ArgumentException("The request texts cannot be null.", nameof(request));
        }

        if (request.ReplyShape is null)
        {
            throw new ArgumentException("The request reply shape cannot be null.", nameof(request));
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("purpose", request.Purpose);
            writer.WriteStartArray("texts");
            foreach (string text in request.Texts)
            {
                if (text is null)
                {
                    throw new ArgumentException("A request text entry cannot be null.", nameof(request));
                }

                writer.WriteStringValue(text);
            }

            writer.WriteEndArray();
            writer.WriteString("replyShape", request.ReplyShape);
            writer.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    public static string Serialize(ModelRequest request) =>
        Encoding.UTF8.GetString(SerializeUtf8(request)).TrimEnd('\n');
}
