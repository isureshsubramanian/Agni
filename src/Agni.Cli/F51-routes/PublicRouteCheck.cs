using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;

namespace Agni.Cli;

internal static class PublicRouteCheck
{
    public static string ProgramName => ProjectTarget.Project?.Project.Name ?? string.Empty;

    public static string ApprovalCommand(string path) => CommandHint.Quoted("contracts", ShownPaths.Diagnostic(path), " --approve");

    public static Task<IReadOnlyList<Diagnostic>> UnapprovedAsync(CheckedProgram program, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        return program.HasErrors
            ? Task.FromResult<IReadOnlyList<Diagnostic>>([])
            : PublicRoutes.CheckAsync([.. ProgramCommands.InFileOrder(program)], ProgramName, ApprovalCommand, cancellationToken);
    }

    public static async Task<int?> RefuseAsync(
        string command, SingleFileCommands.SourceInput source, CheckedProgram program, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        IReadOnlyList<Diagnostic> refused = await UnapprovedAsync(program, cancellationToken).ConfigureAwait(false);
        if (refused.Count == 0)
        {
            return null;
        }

        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, command, source.Path, "errors", ExitCodes.Failures, refused, [], _ => { }, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, refused, [], cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(SingleFileCommands.Summary(source.Path, refused, []).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }
}
