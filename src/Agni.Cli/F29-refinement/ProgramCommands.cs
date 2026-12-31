using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Lock;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class ProgramCommands
{
    public static Task<CheckedProgram> LoadAsync(string path, string text, CancellationToken cancellationToken) =>
        LoadAsync(path, text, false, cancellationToken);

    public static async Task<CheckedProgram> LoadAsync(string path, string text, bool preview, CancellationToken cancellationToken)
    {
        LibrarySettings? librarySettings = ProjectTarget.LibrarySettings;
        var entry = new SourceFile(path, text);
        CheckedProgram program = await AgniCompiler.LoadProgramAsync(entry, ProjectTarget.Current, SingleFileCommands.CompileRoot(), cancellationToken, librarySettings: librarySettings).ConfigureAwait(false);
        IReadOnlyList<PackageUse> uses = PackageUses.Collect(program);
        ProjectPackages? project = ProjectTarget.Project;
        IReadOnlyList<string> needed = ProjectLibraryFiles.ListedPackages(project?.Project);
        if (uses.Count == 0 && needed.Count == 0)
        {
            return program;
        }

        IReadOnlyList<Diagnostic> refused = ProjectPackages.CheckUses(uses, project?.Project);
        if (refused.Count > 0 || project is null)
        {
            PackageUses.Attach(program, refused);
            return program;
        }

        string[] used = [.. uses.Select(static use => use.Name!).Concat(needed).Distinct(StringComparer.OrdinalIgnoreCase)];
        PackagePreparation prepared = preview
            ? await project.PreparePreviewAsync(used, cancellationToken).ConfigureAwait(false)
            : await project.PrepareAsync(used, cancellationToken).ConfigureAwait(false);
        if (prepared.Problems.Count > 0)
        {
            throw new PackageProblemsException(prepared.Problems);
        }

        CheckedProgram withPackages = project.Libraries.References.Count == 0 && project.Contracts.Count == 0
            ? program
            : await AgniCompiler.LoadProgramAsync(entry, ProjectTarget.Current, SingleFileCommands.CompileRoot(), cancellationToken, project.Contracts.Select(static c => c.Module).ToArray(), librarySettings: librarySettings).ConfigureAwait(false);
        PackageUses.Attach(withPackages, ProjectPackages.WithoutLibrary(PackageUses.Collect(withPackages), prepared.WithoutLibrary, project.Project.Target.Moniker));
        foreach ((string key, PackageContractModule contract) in withPackages.Contracts)
        {
            CheckedFile imported = withPackages.Files[key];
            if (imported.HasErrors)
            {
                throw new PackageProblemsException([LibraryImports.CheckProblem(contract, imported)]);
            }
        }

        IReadOnlyList<string> links = await AgniCompiler.CheckLibraryLinksAsync(withPackages, ProjectTarget.Current,
            SingleFileCommands.CompileRoot(), cancellationToken).ConfigureAwait(false);
        if (links.Count > 0)
        {
            throw new PackageProblemsException(links);
        }

        return withPackages;
    }

    public static IEnumerable<CheckedFile> InFileOrder(CheckedProgram program) =>
        program.Files.Where(pair => !program.Contracts.ContainsKey(pair.Key)).Select(static pair => pair.Value).OrderBy(file => Path.GetFileName(file.Tree.File.Path), StringComparer.Ordinal);

    public static async Task<IReadOnlyList<Diagnostic>> LockAsync(CheckedProgram checkedProgram, CoreProgram? program, VerificationReport? report, CancellationToken cancellationToken, bool includeWarnings = false)
    {
        if (checkedProgram.HasErrors)
        {
            return [];
        }

        SourceFile source = checkedProgram.EntryFile.Tree.File;
        IReadOnlyList<Diagnostic> orphaned = await DeepWork.RunAsync(
            () => ApprovalLock.OrphanedBaselines(source, cancellationToken), cancellationToken).ConfigureAwait(false);
        CheckedFile[] locked = [.. InFileOrder(checkedProgram)
            .Where(file => ApprovalLock.BaselineMayExist(Baseline.PathFor(file.Tree.File.Path)))];
        if (locked.Length == 0)
        {
            return orphaned;
        }

        program ??= await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.LowerProgram(checkedProgram, cancellationToken), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        report ??= await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        var diagnostics = new List<Diagnostic>(orphaned);
        foreach (CheckedFile file in locked)
        {
            ContractSheet sheet = ContractsCommand.Sheet(checkedProgram, file, program, report) with
            {
                MayUse = await MayUseList.OfAsync(checkedProgram, file, cancellationToken).ConfigureAwait(false),
            };
            diagnostics.AddRange(await ApprovalLock.CheckAsync(sheet, file.Tree.File, cancellationToken, includeWarnings).ConfigureAwait(false));
        }

        return diagnostics;
    }

    public static Task<IReadOnlyList<Diagnostic>> LibraryApprovalsAsync(CheckedProgram checkedProgram, CancellationToken cancellationToken) =>
        checkedProgram.HasErrors
            ? Task.FromResult<IReadOnlyList<Diagnostic>>([])
            : LibraryTextApprovals.CheckAsync([.. InFileOrder(checkedProgram)],
                static path => CommandHint.Quoted("contracts", ShownPaths.Diagnostic(path), " --approve"), cancellationToken);

    public static VerificationReport ForFile(CoreProgram program, VerificationReport report, SourceFile source, bool includeLibraryRequires = false)
    {
        bool Here(TextSpan span) => program.SourceAt(span) == source;
        bool FromPackage(string function) => program.FindFunction(function)?.Library is not null
            || program.LibraryInterfaceMembers.Keys.Any(key => string.Equals(key.Interface + "." + key.Member, function, StringComparison.Ordinal));
        return report with
        {
            Promises = [.. report.Promises.Where(p => Here(p.Promise.Span)
                || (includeLibraryRequires && source == program.Source && FromPackage(p.Function)))],
            Overflows = [.. report.Overflows.Where(o => Here(o.Operation.Span))],
            Loops = [.. report.Loops.Where(l => Here(l.Promise.Span))],
            Asserts = [.. report.Asserts.Where(a => Here(a.Check.Span))],
            RangeFits = [.. report.RangeFits.Where(a => Here(a.Check.Span))],
            Unwraps = [.. report.Unwraps.Where(a => Here(a.Check.Span))],
            ExitCodes = [.. report.ExitCodes.Where(a => Here(a.Check.Span))],
            DotNetCalls = [.. report.DotNetCalls.Where(c => Here(c.Call.Span))],
            Keepers = [.. report.Keepers.Where(k => Here(k.Check.Span))],
            ProofSteps = [.. report.ProofSteps.Where(p => Here(p.Span))],
        };
    }

    public static IReadOnlyList<HoleView> Holes(CheckedProgram checkedProgram, CoreProgram program) =>
        [.. InFileOrder(checkedProgram).SelectMany(file => ProofCode.Holes(file).Select(hole =>
        {
            int offset = program.Modules?.Positions.FirstOrDefault(module => module.File == file.Tree.File)?.Offset ?? 0;
            return hole with { Span = new TextSpan(hole.Span.Start + offset, hole.Span.Length) };
        }))];
}
