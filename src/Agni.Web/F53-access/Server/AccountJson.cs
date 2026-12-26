using System.Text;
using System.Text.Json;

namespace Agni.Web.Access;

internal static class AccountJson
{
    public static WebAnswer Answer(int status, Action<Utf8JsonWriter> fields)
    {
        using var memory = new MemoryStream();
        using (var json = new Utf8JsonWriter(memory))
        {
            json.WriteStartObject();
            fields(json);
            json.WriteEndObject();
        }

        return new WebAnswer(status, JsonText: Encoding.UTF8.GetString(memory.ToArray()));
    }

    public static WebAnswer Word(int status, string name, string value) => Answer(status, json => json.WriteString(name, value));

    public static string PhoneSecret(string hex)
    {
        const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var written = new StringBuilder();
        int bits = 0;
        int held = 0;
        foreach (byte part in Convert.FromHexString(hex))
        {
            held = ((held << 8) | part) & 0xFFF;
            for (bits += 8; bits >= 5; bits -= 5)
            {
                written.Append(Letters[(held >> (bits - 5)) & 31]);
            }
        }

        return bits == 0 ? written.ToString() : written.Append(Letters[(held << (5 - bits)) & 31]).ToString();
    }

    public static void Texts(Utf8JsonWriter json, string name, IEnumerable<string> values)
    {
        json.WriteStartArray(name);
        foreach (string value in values)
        {
            json.WriteStringValue(value);
        }

        json.WriteEndArray();
    }

    public static string User(long number, string email, IEnumerable<string> roles)
    {
        using var memory = new MemoryStream();
        using (var json = new Utf8JsonWriter(memory))
        {
            json.WriteStartObject();
            json.WriteNumber("id", number);
            json.WriteString("email", email);
            Texts(json, "roles", roles);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }
}
