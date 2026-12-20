using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Lock;
using Agni.Obligations;
using Agni.Semantics;

namespace Agni.Cli;

internal static class ProgramCommands
{
    public static Task<CheckedProgram> LoadAsync(string path, string text, CancellationToken cancellationToken) =>
        AgniCompiler.LoadProgramAsync(new SourceFile(path, text), TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken);

    public static IEnumerable<CheckedFile> InFileOrder(CheckedProgram program) =>
        program.Files.Values.OrderBy(file => Path.GetFileName(file.Tree.File.Path), StringComparer.Ordinal);

    public static async Task<IReadOnlyList<Diagnostic>> LockAsync(CheckedProgram checkedProgram, CoreProgram? program, VerificationReport? report, CancellationToken cancellationToken)
    {
        if (checkedProgram.HasErrors)
        {
            return [];
        }

        CheckedFile[] locked = [.. InFileOrder(checkedProgram)
            .Where(file => ApprovalLock.BaselineMayExist(Baseline.PathFor(file.Tree.File.Path)))];
        if (locked.Length == 0)
        {
            return [];
        }

        program ??= await DeepWork.RunAsync(() => CoreLowering.Lower(checkedProgram), cancellationToken).ConfigureAwait(false);
        report ??= await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        var diagnostics = new List<Diagnostic>();
        foreach (CheckedFile file in locked)
        {
            diagnostics.AddRange(await ApprovalLock.CheckAsync(ContractsCommand.Sheet(checkedProgram, file, program, report), file.Tree.File, cancellationToken).ConfigureAwait(false));
        }

        return diagnostics;
    }

    public static VerificationReport ForFile(CoreProgram program, VerificationReport report, SourceFile source)
    {
        bool Here(TextSpan span) => program.SourceAt(span) == source;
        return report with
        {
            Promises = [.. report.Promises.Where(p => Here(p.Promise.Span))],
            Overflows = [.. report.Overflows.Where(o => Here(o.Operation.Span))],
            Loops = [.. report.Loops.Where(l => Here(l.Promise.Span))],
            Asserts = [.. report.Asserts.Where(a => Here(a.Check.Span))],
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
