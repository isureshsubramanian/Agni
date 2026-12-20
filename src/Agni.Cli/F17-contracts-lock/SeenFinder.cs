using Agni.Lock;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed class SeenFinder(
    SingleFileCommands.SourceInput source, SyntaxTree tree, Baseline? old, Dictionary<string, QualityRecord> quality, string reviewer)
{
    private List<SpecFinding>? findings;

    public async Task<string?> FindAsync(string id, CancellationToken cancellationToken)
    {
        foreach ((string function, QualityRecord record) in quality)
        {
            if (record.Findings.ContainsKey(id))
            {
                return function;
            }
        }

        List<SpecFinding> current = await FindingsAsync(cancellationToken).ConfigureAwait(false);
        SpecFinding? finding = current.Find(f => f.Id == id && f.Kind != "not-checked");
        return finding is null || IsImportant(finding.Function) ? null : finding.Function;
    }

    public async Task<List<(string Id, string Function)>> AllOpenAsync(CancellationToken cancellationToken)
    {
        var open = new List<(string Id, string Function)>();
        foreach ((string function, QualityRecord record) in quality.Where(q => IsImportant(q.Key)))
        {
            foreach ((string id, IReadOnlyList<string> names) in record.Findings)
            {
                if (!id.StartsWith(function + "-" + Suggestions.ImpossibleKind + "-", StringComparison.Ordinal)
                    && !names.Contains(reviewer, StringComparer.Ordinal))
                {
                    open.Add((id, function));
                }
            }
        }

        foreach (SpecFinding finding in await FindingsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (finding.Kind != "not-checked" && finding.Kind != Suggestions.ImpossibleKind && !IsImportant(finding.Function)
                && quality.GetValueOrDefault(finding.Function)?.HasSeen(finding.Id) != true
                && !open.Contains((finding.Id, finding.Function)))
            {
                open.Add((finding.Id, finding.Function));
            }
        }

        return open;
    }

    public QualityRecord RecordFor(ContractSheet sheet, string function)
    {
        if (quality.GetValueOrDefault(function) is { } record)
        {
            return record;
        }

        SheetFunction owner = sheet.Functions.First(f => f.Name == function);
        return new QualityRecord(QualityRecord.Fingerprint(owner), false, null, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));
    }

    private bool IsImportant(string function) => old?.Important.Contains(function, StringComparer.Ordinal) == true;

    private async Task<List<SpecFinding>> FindingsAsync(CancellationToken cancellationToken) =>
        findings ??= await SpecCommand.InspectAsync(source, tree, cancellationToken).ConfigureAwait(false);
}
