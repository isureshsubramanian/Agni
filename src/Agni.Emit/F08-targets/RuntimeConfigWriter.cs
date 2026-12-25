using System.Text;
using System.Text.Json;
using Agni.Runtime;

namespace Agni.Emit;

public static class RuntimeConfigWriter
{
    public static string Write(TargetProfile profile) => Write(profile, invariantGlobalization: true);

    internal static string Write(TargetProfile profile, bool invariantGlobalization, string? oldestVersion = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("runtimeOptions");
            writer.WriteString("tfm", profile.Moniker);
            string coreVersion = profile.Major == JsonVersion.Major && oldestVersion is not null ? oldestVersion : profile.FrameworkMinimumVersion;
            if (profile.IsWeb)
            {
                writer.WriteStartArray("frameworks");
                WriteFramework(writer, profile.FrameworkName, coreVersion);
                WriteFramework(writer, TargetProfile.WebFrameworkName, profile.FrameworkMinimumVersion);
                writer.WriteEndArray();
            }
            else
            {
                writer.WritePropertyName("framework");
                WriteFramework(writer, profile.FrameworkName, coreVersion);
            }

            writer.WriteStartObject("configProperties");
            writer.WriteBoolean("System.Globalization.Invariant", invariantGlobalization);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WriteFramework(Utf8JsonWriter writer, string name, string version)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("version", version);
        writer.WriteEndObject();
    }
}
