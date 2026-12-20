using System.Numerics;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Foundation.Probes;

internal static class V05BuiltInsTests
{
    [Test]
    private static async Task V05_json_and_big_numbers_come_with_dotnet_itself(CancellationToken cancellationToken)
    {
        await Task.Yield();

        BigInteger big = BigInteger.Pow(2, 200) + 1;
        Check.Equal("1606938044258990275541962092341162602522202993782792835301377", big.ToString(System.Globalization.CultureInfo.InvariantCulture), "2 to the power 200, plus 1");

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("code", "AGNI1001");
            writer.WriteNumber("line", 7);
            writer.WriteEndObject();
        }

        using JsonDocument document = JsonDocument.Parse(Encoding.UTF8.GetString(buffer.ToArray()));
        Check.Equal("AGNI1001", document.RootElement.GetProperty("code").GetString(), "code");
        Check.Equal(7, document.RootElement.GetProperty("line").GetInt32(), "line");

        string dotnetLibraries = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        Check.Equal(dotnetLibraries, Path.GetDirectoryName(typeof(BigInteger).Assembly.Location), "where big numbers come from");
        Check.Equal(dotnetLibraries, Path.GetDirectoryName(typeof(JsonDocument).Assembly.Location), "where JSON comes from");
    }
}
