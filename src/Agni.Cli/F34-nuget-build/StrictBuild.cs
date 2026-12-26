using System.Globalization;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class StrictBuild
{
    public const string Detail =
        " With checks = \"strict\" in agni.toml, build and run first prove the program as agni verify does, and refuse it with AGNI3633 at every place that may stop it.";

    public static bool IsOn(ProjectPackages? project) =>
        project is not null && string.Equals(project.Project.Checks, ProjectFileReader.StrictChecks, StringComparison.Ordinal);

    public static async Task<int?> RefuseAsync(
        string command, SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, bool json, bool msbuild, Agni.Cache.ICertificateStore? store,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(checkedProgram);
        if (!IsOn(ProjectTarget.Project) || checkedProgram.HasErrors)
        {
            return null;
        }

        CoreProgram? program = await DeepWork.RunAsync(() =>
        {
            CoreProgram lowered = CoreLowering.LowerProgram(checkedProgram, cancellationToken);
            return CodeGenerator.CheckProgram(lowered, allowLibrary: true).Count > 0 ? null : LibraryProvided.WithoutTests(lowered);
        }, cancellationToken).ConfigureAwait(false);
        if (program is null)
        {
            return null;
        }

        VerificationReport report = await Counterexamples.VerifyAsync(
            program, new VerifyOptions { CertificateStore = store }, runMain: true, new ReplayRuns(), null, SolverBudget.Default, cancellationToken).ConfigureAwait(false);
        return await RefuseAsync(command, source.Path, program, report, json, msbuild, output, error, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<int?> RefuseAsync(
        string command, string path, CoreProgram program, VerificationReport report, bool json, bool msbuild,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        Diagnostic[] places = Places(program, WrittenVerdicts.ForReport(program, report));
        if (places.Length == 0)
        {
            return null;
        }

        if (msbuild)
        {
            await SingleFileCommands.WriteBuildDiagnosticsAsync(error, path, places, [], cancellationToken).ConfigureAwait(false);
        }
        else if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, command, path, command == "run" ? "not-built" : "errors", ExitCodes.Failures, places, [], _ => { }, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, places, [], cancellationToken).ConfigureAwait(false);
            string count = places.Length == 1 ? "1 place" : places.Length.ToString(CultureInfo.InvariantCulture) + " places";
            await error.WriteLineAsync($"Not built: {count} may stop this program, and agni.toml says checks = \"strict\".".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    internal static Diagnostic[] Places(CoreProgram program, VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        var found = new List<Diagnostic>();
        void Add(bool safe, string what, string reason, TextSpan span)
        {
            if (safe)
            {
                return;
            }

            SourceFile file = program.SourceAt(span);
            int start = Math.Clamp(program.LocalOffset(span.Start, span), 0, file.Text.Length);
            int length = Math.Clamp(span.Length, 0, file.Text.Length - start);
            found.Add(new Diagnostic(DiagnosticCodes.StrictBuildRefused.Code, Severity.Error, what + ": " + reason, new SourceLocation(file, new TextSpan(start, length))));
        }

        foreach (PromiseVerdict promise in report.Promises)
        {
            Add(promise.NoCaller || (promise.Proved && !promise.IsBroken), "The promise '" + promise.Promise.Text + "' is not proved", promise.Reason, promise.Promise.Span);
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            Add(loop.Proved && !loop.IsBroken, "The loop promise '" + loop.Promise.Text + "' is not proved", loop.Reason, loop.Promise.Span);
        }

        foreach (AssertVerdict check in report.InnerChecks)
        {
            string what = check.Check.IsUnwrap ? "'" + check.Check.Description + "' may stop the program"
                : check.Check.IsRangeFit ? "The value may not fit " + check.Check.Promiser + " where " + check.Check.Description
                : "'" + VerifyCommand.CheckText(check.Check) + "' may fail";
            Add(check.Proved && !check.IsBroken, what, check.Reason, check.Check.Span);
        }

        foreach (DotNetCallVerdict call in report.DotNetCalls)
        {
            Add(false, "The .NET call " + call.Call.Target.FullMemberName + " may stop the program", call.Reason, call.Call.Span);
        }

        foreach (KeeperVerdict keeper in report.Keepers)
        {
            Add(keeper.Proved && !keeper.IsBroken, "It is not proved that " + keeper.Shown, keeper.Reason, keeper.Check.Span);
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            Add(overflow.Proved && !overflow.IsBroken, "'" + VerifyCommand.OperationShown(overflow.Operation.Operation) + "' may stop the program", overflow.Reason, overflow.Operation.Span);
        }

        return [.. found.OrderBy(static d => d.Location.File.Path, StringComparer.Ordinal).ThenBy(static d => d.Location.Span.Start)];
    }
}
