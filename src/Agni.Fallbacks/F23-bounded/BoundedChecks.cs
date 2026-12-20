using Agni.Core;
using Agni.Obligations;
using Agni.Prover;

namespace Agni.Fallbacks;

public static class BoundedChecks
{
    public static Task<VerificationReport> VerifyAsync(CoreProgram program, int bound, bool runMain, CancellationToken cancellationToken) =>
        VerifyAsync(program, bound, runMain, SolverBudget.Default, cancellationToken);

    public static async Task<VerificationReport> VerifyAsync(
        CoreProgram program, int bound, bool runMain, SolverBudget? solver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        var runs = new ReplayRuns();
        VerificationReport plain = await Counterexamples.VerifyAsync(program, runMain, runs, null, solver, cancellationToken).ConfigureAwait(false);
        BoundedRun? run = await RunAsync(program, plain, bound, runMain, runs, null, solver, cancellationToken).ConfigureAwait(false);
        return run is null ? plain : BoundedVerifier.Merge(program, plain, run);
    }

    public static Task<BoundedRun?> RunAsync(CoreProgram program, VerificationReport plain, int bound, bool runMain, CancellationToken cancellationToken) =>
        RunAsync(program, plain, bound, runMain, new ReplayRuns(), null, SolverBudget.Default, cancellationToken);

    public static Task<BoundedRun?> RunAsync(
        CoreProgram program, VerificationReport plain, int bound, bool runMain, ReplayRuns runs, Action<ProofProgress>? progress, CancellationToken cancellationToken) =>
        RunAsync(program, plain, bound, runMain, runs, progress, SolverBudget.Default, cancellationToken);

    public static async Task<BoundedRun?> RunAsync(
        CoreProgram program, VerificationReport plain, int bound, bool runMain, ReplayRuns runs, Action<ProofProgress>? progress, SolverBudget? solver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(runs);
        if (plain.Promises.All(static p => p.Proved || p.IsBroken) && plain.Overflows.All(static o => o.Proved || o.IsBroken) && plain.Asserts.Concat(plain.RangeFits).All(static a => a.Proved || a.IsBroken)
            && plain.Keepers.All(static k => k.Proved || k.IsBroken))
        {
            return null;
        }

        BoundedRun run = await Diagnostics.DeepWork.RunAsync(() => BoundedVerifier.Verify(program, bound, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
        VerificationReport replayed = await Counterexamples.ReplayAsync(program, run.Report, runMain, runs, cancellationToken).ConfigureAwait(false);
        run = run with { Report = replayed };
        if (solver is null || !run.NeedsSolver)
        {
            return run;
        }

        SolverBudget remaining = solver with { FileWork = Math.Max(0, solver.FileWork - plain.SolverWork) };
        BoundedRun solved = await Diagnostics.DeepWork.RunAsync(
            () => BoundedVerifier.VerifyAfterReplay(program, run, remaining, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
        VerificationReport solvedReplayed = await Counterexamples.ReplayAsync(program, solved.Report, runMain, runs, cancellationToken).ConfigureAwait(false);
        return solved with { Report = solvedReplayed };
    }
}
