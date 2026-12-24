using System.Text;
using System.Text.Json;

namespace Agni.Emit;

public static class RuntimeConfigWriter
{
    public static string Write(TargetProfile profile) => Write(profile, invariantGlobalization: true);

    internal static string Write(TargetProfile profile, bool invariantGlobalization)
    {
        ArgumentNullException.ThrowIfNull(profile);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("runtimeOptions");
            writer.WriteString("tfm", profile.Moniker);
            writer.WriteStartObject("framework");
            writer.WriteString("name", profile.FrameworkName);
            writer.WriteString("version", profile.FrameworkMinimumVersion);
            writer.WriteEndObject();
            writer.WriteStartObject("configProperties");
            writer.WriteBoolean("System.Globalization.Invariant", invariantGlobalization);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}
