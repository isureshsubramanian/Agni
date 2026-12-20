using Agni.Core;
using Agni.Obligations;

namespace Agni.Fallbacks;

public static class BoundedChecks
{
    public static async Task<VerificationReport> VerifyAsync(CoreProgram program, int bound, bool runMain, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        VerificationReport plain = await Counterexamples.VerifyAsync(program, runMain, cancellationToken).ConfigureAwait(false);
        BoundedRun? run = await RunAsync(program, plain, bound, runMain, cancellationToken).ConfigureAwait(false);
        return run is null ? plain : BoundedVerifier.Merge(program, plain, run);
    }

    public static Task<BoundedRun?> RunAsync(CoreProgram program, VerificationReport plain, int bound, bool runMain, CancellationToken cancellationToken) =>
        RunAsync(program, plain, bound, runMain, new ReplayRuns(), null, cancellationToken);

    public static async Task<BoundedRun?> RunAsync(
        CoreProgram program, VerificationReport plain, int bound, bool runMain, ReplayRuns runs, Action<ProofProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(plain);
        ArgumentNullException.ThrowIfNull(runs);
        if (plain.Promises.All(static p => p.Proved || p.IsBroken) && plain.Overflows.All(static o => o.Proved || o.IsBroken) && plain.Asserts.All(static a => a.Proved || a.IsBroken))
        {
            return null;
        }

        BoundedRun run = await Diagnostics.DeepWork.RunAsync(() => BoundedVerifier.Verify(program, bound, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
        VerificationReport replayed = await Counterexamples.ReplayAsync(program, run.Report, runMain, runs, cancellationToken).ConfigureAwait(false);
        return run with { Report = replayed };
    }
}
