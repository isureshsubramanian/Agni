using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Agni.Runtime;

public static class StopReport
{
    public const string Variable = "AGNI_STOP_REPORT";

    public const string TimeProperty = "time";

    public const string ProgramProperty = "program";

    public const string StopProperty = "stop";

    private static readonly JsonWriterOptions LineLayout = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Lock s_writing = new();

    public static string? Target()
    {
        string? path = Environment.GetEnvironmentVariable(Variable);
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public static string ProgramName()
    {
        string? name = Assembly.GetEntryAssembly()?.GetName().Name;
        return string.IsNullOrEmpty(name) ? "program" : name;
    }

    public static string Line(DateTimeOffset time, string program, string stopMessage)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(stopMessage);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, LineLayout))
        {
            writer.WriteStartObject();
            writer.WriteString(TimeProperty, time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
            writer.WriteString(ProgramProperty, program);
            writer.WriteString(StopProperty, stopMessage.TrimEnd('\r', '\n'));
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    public static string? TryAppend(string stopMessage)
    {
        ArgumentNullException.ThrowIfNull(stopMessage);
        string? path = Target();
        if (path is null)
        {
            return null;
        }

        try
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(Line(DateTimeOffset.UtcNow, ProgramName(), stopMessage));
            lock (s_writing)
            {
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return "Agni could not add this stop to the stop report " + path + " named by " + Variable + ": " + exception.Message + "\n";
        }
    }
}
