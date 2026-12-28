using System.Buffers;
using System.Text.Json;

namespace AgniWatch;

public sealed class FileEventLog : IEventLog
{
    private readonly Lock gate = new();
    private readonly FileStream file;
    private readonly string version;

    public FileEventLog(string folder, string version)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Directory.CreateDirectory(folder);
        this.version = version;
        file = new FileStream(System.IO.Path.Combine(folder, "security.log"), FileMode.Append, FileAccess.Write, FileShare.Read);
    }

    public bool CanWrite { get; private set; } = true;

    public void Write(Happening happening)
    {
        ArgumentNullException.ThrowIfNull(happening);
        ArrayBufferWriter<byte> line = new();
        using (Utf8JsonWriter json = new(line))
        {
            json.WriteStartObject();
            json.WriteString("time", DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
            json.WriteString("event", $"WEB-{happening.Kind.Number:0000}");
            json.WriteString("weight", happening.Kind.Weight.ToString());
            json.WriteString("meaning", happening.Kind.Meaning);
            json.WriteString("request", happening.Request);
            json.WriteString("who", happening.Who);
            json.WriteString("from", happening.From);
            json.WriteString("address", happening.Address);
            json.WriteNumber("status", happening.Status);
            json.WriteNumber("ms", happening.Milliseconds);
            json.WriteString("detail", happening.Detail);
            json.WriteString("version", version);
            json.WriteEndObject();
        }

        line.Write("\n"u8);
        lock (gate)
        {
            try
            {
                file.Write(line.WrittenSpan);
                file.Flush();
                CanWrite = true;
            }
            catch (IOException)
            {
                CanWrite = false;
            }
        }
    }

    public ValueTask DisposeAsync() => file.DisposeAsync();
}
