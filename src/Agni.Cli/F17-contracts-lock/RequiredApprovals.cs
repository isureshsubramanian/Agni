using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class RequiredApprovals
{
    public static async Task<IReadOnlyList<Diagnostic>> MissingAsync(CheckedProgram program, Severity severity, CancellationToken cancellationToken)
    {
        if (program.HasErrors
            || !string.Equals(ProjectTarget.Project?.Project.Approvals, ProjectFileReader.RequiredApprovals, StringComparison.Ordinal))
        {
            return [];
        }

        var missing = new List<Diagnostic>();
        foreach (CheckedFile file in ProgramCommands.InFileOrder(program))
        {
            SourceFile source = file.Tree.File;
            string path = Baseline.PathFor(source.Path);
            (Baseline? baseline, _, Diagnostic? error) = await ApprovalLock
                .ReadAsync(source, path, Path.GetFileName(path), cancellationToken).ConfigureAwait(false);
            if (error is not null || baseline is { ExamplesOnly: false, Sealed: true })
            {
                continue;
            }

            ContractSheet sheet = await DeepWork.RunAsync(() => SheetBuilder.Build(file.Tree, checkedFile: file, program: program), cancellationToken).ConfigureAwait(false);
            MayUseEntry[] used = file == program.EntryFile
                ? [.. (await MayUseList.OfAsync(program, file, cancellationToken).ConfigureAwait(false)).Skip(1).Where(static entry => entry.Words.Count > 0)]
                : [];
            bool hasPromises = HasSomethingToApprove(sheet);
            if (!hasPromises && used.Length == 0)
            {
                continue;
            }

            string why = !hasPromises
                ? $"{Path.GetFileName(source.Path)} has no approval that covers what the program may use ({string.Join("; ", used.Select(static entry => entry.Title + ": " + MayUseSheet.Reading(entry)))})"
                : baseline is { ExamplesOnly: false }
                ? $"{Path.GetFileName(path)} was written by an Agni version before 2.3.0, so a change by hand would not be noticed"
                : $"{Path.GetFileName(source.Path)} has promises or rules but no approval";
            missing.Add(new Diagnostic((hasPromises ? DiagnosticCodes.PromiseNotApproved : DiagnosticCodes.MayUseNotApproved).Code, severity,
                $"{why}, and agni.toml says approvals = \"required\". A person reviews the file and runs {CommandHint.Quoted("contracts", ShownPaths.Diagnostic(source.Path), " --approve")}.",
                new SourceLocation(source, new TextSpan(0, 0))) { HasPosition = false });
        }

        return missing;
    }

    private static bool HasSomethingToApprove(ContractSheet sheet) =>
        sheet.Functions.Any(static function => function.Promises.Count > 0)
        || sheet.Interfaces.Any(static item => item.Members.Any(static member => member.Promises.Count > 0))
        || sheet.TypeFacts.Count > 0 || sheet.DeclaredTypeRules.Count > 0 || sheet.KeeperRules.Count > 0
        || sheet.Foreign.Count > 0 || sheet.Refinement is not null;
}
