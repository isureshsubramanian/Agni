using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record QualityRecord(
    string PromiseFingerprint,
    bool ChecksRun,
    SecondOpinionRecord? SecondOpinion,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Findings)
{
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new SecondOpinionJson() },
    };

    public static string Fingerprint(SheetFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        byte[] promise = JsonSerializer.SerializeToUtf8Bytes(new
        {
            function.Name,
            function.Header,
            Promises = function.Promises.Select(p => new
            {
                p.Kind,
                p.Text,
                p.Key,
                Helpers = p.Helpers.OrderBy(h => h.Name, StringComparer.Ordinal),
            }),
        });
        return Convert.ToHexStringLower(SHA256.HashData(promise));
    }

    public static QualityRecord Create(SheetFunction function, bool checksRun, SecondOpinionRecord? secondOpinion, IEnumerable<SpecFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(findings);
        var open = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (SpecFinding finding in findings.Concat(secondOpinion?.Findings ?? []))
        {
            if (string.Equals(finding.Function, function.Name, StringComparison.Ordinal)
                && !string.Equals(finding.Kind, "not-checked", StringComparison.Ordinal))
            {
                open.TryAdd(finding.Id, []);
            }
        }

        return new QualityRecord(Fingerprint(function), checksRun, secondOpinion, open);
    }

    public bool IsCurrent(SheetFunction function) => PromiseFingerprint == Fingerprint(function);

    public bool HasCurrentSecondOpinion(string? currentOpinionFingerprint) =>
        SecondOpinion is { } opinion
        && currentOpinionFingerprint is not null
        && string.Equals(opinion.PromiseFingerprint, currentOpinionFingerprint, StringComparison.Ordinal)
        && opinion.Outcome is SecondOpinionRecord.Agree or SecondOpinionRecord.Differ;

    public bool HasSeen(string id) => Findings.TryGetValue(id, out var names) && names.Count > 0;

    public bool ReviewerSawAll(string name) => Findings.Values.All(names => names.Contains(name, StringComparer.Ordinal));

    public QualityRecord MarkSeen(string id, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var findings = new Dictionary<string, IReadOnlyList<string>>(Findings, StringComparer.Ordinal);
        var names = findings.GetValueOrDefault(id) ?? [];
        findings[id] = names.Contains(name, StringComparer.Ordinal) ? names : [.. names, name];
        return this with { Findings = findings };
    }

    internal static Dictionary<string, QualityRecord> Read(JsonElement root, List<string> problems)
    {
        var records = new Dictionary<string, QualityRecord>(StringComparer.Ordinal);
        if (!root.TryGetProperty("quality", out JsonElement value))
        {
            return records;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            problems.Add("quality must be an object");
            return records;
        }

        foreach (JsonProperty item in value.EnumerateObject())
        {
            try
            {
                QualityRecord? record = item.Value.Deserialize<QualityRecord>(JsonOptions);
                if (string.IsNullOrWhiteSpace(item.Name) || record is null || !record.Valid()
                    || !records.TryAdd(item.Name, record))
                {
                    problems.Add($"invalid or duplicate quality record for {item.Name}");
                }
            }
            catch (JsonException)
            {
                problems.Add($"invalid quality record for {item.Name}");
            }
        }

        return records;
    }

    private bool Valid() =>
        PromiseFingerprint is not null && PromiseFingerprint.Length == 64 && PromiseFingerprint.All(char.IsAsciiHexDigitLower)
        && Findings is not null
        && (SecondOpinion is null || SecondOpinionJson.Valid(SecondOpinion))
        && Findings.All(f => !string.IsNullOrWhiteSpace(f.Key) && f.Value is not null
            && f.Value.All(name => name is not null && NamedApprovals.Valid(name) && name == name.Trim()));

    private sealed class SecondOpinionJson : JsonConverter<SecondOpinionRecord>
    {
        private const string FingerprintName = "promiseFingerprint";

        private const string ModelAName = "modelA";

        private const string ModelBName = "modelB";

        private const string OutcomeName = "outcome";

        private const string InputsName = "inputs";

        private const string NameName = "name";

        private const string ValueName = "value";

        public static bool Valid(SecondOpinionRecord record) =>
            record.PromiseFingerprint.Length > 0 && record.PromiseFingerprint.All(char.IsAsciiHexDigitLower)
            && !string.IsNullOrWhiteSpace(record.ModelA) && !string.IsNullOrWhiteSpace(record.ModelB)
            && record.Outcome is SecondOpinionRecord.Agree or SecondOpinionRecord.Differ or SecondOpinionRecord.NoUsablePromise or SecondOpinionRecord.NotChecked
            && record.Inputs.All(static i => i.Name is not null && i.Value is not null);

        public override SecondOpinionRecord Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException("a second opinion must be an object");
            }

            var inputs = new List<(string Name, string Value)>();
            foreach (JsonElement input in Property(root, InputsName, JsonValueKind.Array).EnumerateArray())
            {
                if (input.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("a second-opinion input must be an object");
                }

                inputs.Add((Text(input, NameName), Text(input, ValueName)));
            }

            return new SecondOpinionRecord(Text(root, FingerprintName), Text(root, ModelAName), Text(root, ModelBName), Text(root, OutcomeName), inputs);
        }

        public override void Write(Utf8JsonWriter writer, SecondOpinionRecord value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            ArgumentNullException.ThrowIfNull(value);
            writer.WriteStartObject();
            writer.WriteString(FingerprintName, value.PromiseFingerprint);
            writer.WriteString(ModelAName, value.ModelA);
            writer.WriteString(ModelBName, value.ModelB);
            writer.WriteString(OutcomeName, value.Outcome);
            writer.WriteStartArray(InputsName);
            foreach ((string name, string text) in value.Inputs)
            {
                writer.WriteStartObject();
                writer.WriteString(NameName, name);
                writer.WriteString(ValueName, text);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        private static JsonElement Property(JsonElement owner, string name, JsonValueKind kind) =>
            owner.TryGetProperty(name, out JsonElement value) && value.ValueKind == kind
                ? value
                : throw new JsonException("a second opinion needs '" + name + "'");

        private static string Text(JsonElement owner, string name) => Property(owner, name, JsonValueKind.String).GetString() ?? string.Empty;
    }
}
