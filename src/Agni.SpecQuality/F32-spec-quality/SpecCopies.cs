using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public sealed record SpecCheck(CheckedFile File, CheckedProgram? Program)
{
    public bool HasErrors => Program?.HasErrors ?? File.HasErrors;

    public Diagnostic? FirstError =>
        (Program?.AllDiagnostics ?? File.AllDiagnostics).FirstOrDefault(static d => d.Severity == Severity.Error);

    public CoreProgram Lower() => Program is { } program ? CoreLowering.Lower(program) : CoreLowering.Lower(File);
}

public static class SpecCopies
{
    public static bool UsesOtherFiles(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return tree.Root.ChildNodes().Any(static node => node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine && !node.ChildNodes().Any());
    }

    public static async Task<SpecCheck> CheckAsync(SpecSource source, SyntaxTree tree, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(tree);
        if (source.CheckProgram is { } checkProgram && UsesOtherFiles(tree))
        {
            CheckedProgram program = await checkProgram(tree.File.Path, tree.File.Text, cancellationToken).ConfigureAwait(false);
            return new SpecCheck(program.EntryFile, program);
        }

        CheckedFile file = source.Check is { } check
            ? await check(tree, cancellationToken).ConfigureAwait(false)
            : await DeepWork.RunAsync(() => Checker.Check(tree), cancellationToken).ConfigureAwait(false);
        return new SpecCheck(file, null);
    }

    public static string CoreName(CoreProgram program, string function)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(function);
        if (program.Modules is null)
        {
            return function;
        }

        return program.Functions
            .FirstOrDefault(f => program.SourceOf(f) == program.Source && string.Equals(program.NameInFile(f), function, StringComparison.Ordinal))?.Name
            ?? function;
    }
}
