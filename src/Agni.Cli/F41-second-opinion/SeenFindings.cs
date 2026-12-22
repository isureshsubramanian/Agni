using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class SeenFindings
{
    public static async Task RemoveSeenAsync(
        string sourcePath, SyntaxTree tree, CheckedFile checkedFile, List<SpecFinding> findings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(findings);
        string baselinePath = Baseline.PathFor(sourcePath);
        if (!File.Exists(baselinePath))
        {
            return;
        }

        Baseline? baseline = Baseline.Read(await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false)).Baseline;
        if (baseline is null || baseline.Quality.Count == 0)
        {
            return;
        }

        ContractSheet sheet = SheetBuilder.Build(tree, checkedFile: checkedFile);
        Dictionary<string, QualityRecord> quality = ApprovalLock.CurrentQuality(sheet, baseline);
        findings.RemoveAll(f => f.Kind != "impossible-requires" && quality.GetValueOrDefault(f.Function)?.HasSeen(f.Id) == true);
    }

    public static async Task<IReadOnlySet<string>> SeenIdsAsync(
        string sourcePath, CheckedProgram program, IReadOnlyList<SpecFinding> findings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string baselinePath = Baseline.PathFor(sourcePath);
        if (!File.Exists(baselinePath))
        {
            return seen;
        }

        Baseline? baseline = Baseline.Read(await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false)).Baseline;
        if (baseline is null || baseline.Quality.Count == 0)
        {
            return seen;
        }

        ContractSheet sheet = SheetBuilder.Build(program.EntryFile.Tree, checkedFile: program.EntryFile, program: program);
        Dictionary<string, QualityRecord> quality = ApprovalLock.CurrentQuality(sheet, baseline);
        foreach (SpecFinding finding in findings)
        {
            if (finding.Kind != "impossible-requires" && quality.GetValueOrDefault(finding.Function)?.HasSeen(finding.Id) == true)
            {
                seen.Add(finding.Id);
            }
        }

        return seen;
    }
}
