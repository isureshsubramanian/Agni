using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class SpecQualityBaseline
{
    public static async Task<string?> SaveAsync(
        string sourcePath, CheckedProgram program, IReadOnlyDictionary<string, bool> checks,
        IReadOnlyList<SpecFinding> findings, IReadOnlyList<SecondOpinionRecord> opinions, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        foreach (string path in Baseline.PathsFor(sourcePath).Where(ApprovalLock.BaselineMayExist))
        {
            string? warning = await SaveOneAsync(path, program, checks, findings, opinions, cancellationToken).ConfigureAwait(false);
            if (warning is not null)
            {
                warnings.Add(warning);
            }
        }

        return warnings.Count == 0 ? null : string.Join("\n", warnings);
    }

    private static async Task<string?> SaveOneAsync(
        string path, CheckedProgram program, IReadOnlyDictionary<string, bool> checks,
        IReadOnlyList<SpecFinding> findings, IReadOnlyList<SecondOpinionRecord> opinions, CancellationToken cancellationToken)
    {
        if (await ReadAsync(path, cancellationToken).ConfigureAwait(false) is not { } existing
            || !existing.Baseline.Important.Any(checks.ContainsKey))
        {
            return null;
        }

        CheckedFile file = program.EntryFile;
        ContractSheet sheet = SheetBuilder.Build(file.Tree, checkedFile: file, program: program);
        (string head, string? section, string tail) = SplitQuality(existing.Text);
        JsonObject quality = section is null ? new JsonObject() : JsonNode.Parse(section)!.AsObject();
        foreach (SheetFunction function in sheet.Functions)
        {
            if (!existing.Baseline.Important.Contains(function.Name, StringComparer.Ordinal)
                || !checks.TryGetValue(function.Name, out bool checksRun))
            {
                continue;
            }

            SecondOpinionRecord? opinion = opinions.FirstOrDefault(r => r.Function == function.Name
                && r.Outcome is SecondOpinionRecord.Agree or SecondOpinionRecord.Differ
                && r.AnswerA.Count > 0 && r.AnswerB.Count > 0);
            QualityRecord? previous = existing.Baseline.Quality.GetValueOrDefault(function.Name);
            bool keepOpinion = opinion is null && previous?.SecondOpinion is not null
                && previous.PromiseFingerprint == QualityRecord.Fingerprint(function);
            QualityRecord record = QualityRecord.Create(function, checksRun, keepOpinion ? previous!.SecondOpinion : opinion, findings);
            if (previous?.PromiseFingerprint == record.PromiseFingerprint)
            {
                IEnumerable<string> ids = record.Findings.Keys;
                if (keepOpinion)
                {
                    ids = ids.Union(previous.Findings.Keys.Where(static id =>
                        id.Contains("-" + SecondOpinion.FindingKind + "-", StringComparison.Ordinal)), StringComparer.Ordinal);
                }

                record = record with
                {
                    Findings = ids.ToDictionary(id => id,
                        id => previous.Findings.GetValueOrDefault(id) ?? [], StringComparer.Ordinal),
                };
            }

            quality[function.Name] = JsonSerializer.SerializeToNode(record, QualityRecord.JsonOptions);
        }

        string updated = ApprovalSeal.Apply(head + quality.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + tail, add: false);
        if (updated != existing.Text)
        {
            try
            {
                await Baseline.WriteBytesAtomicallyAsync(path, [.. existing.Encoding.GetPreamble(), .. existing.Encoding.GetBytes(updated)], existing.Text, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (FileWriteException.IsWriteFailure(exception))
            {
                return exception is BaselineChangedException
                    ? $"The quality results were not saved: another command changed {Path.GetFileName(path)} while agni spec was working. Run agni spec again."
                    : $"The quality results were not saved in {Path.GetFileName(path)} ({FileWriteException.Reason(exception)}). Approval needs them: make the file writable, then run agni spec again.";
            }
        }

        return null;
    }

    private static async Task<(Baseline Baseline, string Text, Encoding Encoding)?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var reader = new StreamReader(path, new UTF8Encoding(false, true));
            string text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            return Baseline.Read(text).Baseline is { Important.Count: > 0 } baseline ? (baseline, text, reader.CurrentEncoding) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static (string Head, string? Section, string Tail) SplitQuality(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(utf8);
        _ = reader.Read();
        int start = -1;
        int end = -1;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool isQuality = reader.ValueTextEquals("quality"u8);
            _ = reader.Read();
            int valueStart = (int)reader.TokenStartIndex;
            reader.Skip();
            if (isQuality)
            {
                start = valueStart;
                end = (int)reader.BytesConsumed;
            }
        }

        if (start >= 0)
        {
            int first = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, start));
            int last = first + Encoding.UTF8.GetCharCount(utf8.AsSpan(start, end - start));
            return (text[..first], text[first..last], text[last..]);
        }

        int close = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, (int)reader.TokenStartIndex));
        return (text[..close] + ",\"quality\": ", null, text[close..]);
    }
}
