using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace AgniWatch.Switches;

internal sealed record SwitchEntry(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] string Target,
    [property: JsonRequired] bool On,
    [property: JsonRequired] string Who,
    [property: JsonRequired] string Why,
    [property: JsonRequired] Guid Id)
{
    public const string ReadOnly = "read-only";
    public const string Keys = "keys";
    public const string Person = "person";
    public const string Network = "network";
    public const int MostReason = 200;

    public string Setting => Kind == Keys ? (On ? "keys off" : "keys on")
        : Kind == ReadOnly ? (On ? "read-only on" : "read-only off")
        : $"{(On ? "block" : "unblock")} {Kind} {Target}";

    public static string PersonTarget(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0
            ? number.ToString(CultureInfo.InvariantCulture) : "";

    public static string Reason(string text) =>
        text.EnumerateRunes().Count() <= MostReason ? LogText.Clean(text).Trim() : "";

    public static SwitchEntry[] Latest(SwitchEntry[] entries) =>
        [.. entries.Reverse().DistinctBy(static one => (one.Kind, one.Target)).Reverse()];

    public bool IsWhole() =>
        Id != Guid.Empty && !string.IsNullOrWhiteSpace(Who) && Who.Length <= 512 && !string.IsNullOrWhiteSpace(Why) && Why.Length <= 512
        && Target is not null && Kind switch
        {
            ReadOnly or Keys => Target.Length == 0,
            Person => Target.Length > 0 && PersonTarget(Target) == Target,
            Network => NetworkAddress.Read(Target) == (Target, false) && Target.Length > 0,
            _ => false,
        };
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(SwitchEntry[]))]
internal sealed partial class SwitchJson : JsonSerializerContext;
