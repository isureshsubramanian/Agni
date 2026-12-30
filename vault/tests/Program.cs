using Agni.TestRunner;
using Agni.Vault.Tests;

if (args is ["--trial-host"])
{
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    await LiveTrial.ServeAsync(stop.Token).ConfigureAwait(false);
    return 0;
}

if (args is ["--live"])
{
    var trial = TestDiscovery.Discover(typeof(Program).Assembly).Single(test => test.FullGate);
    var result = await TestExecutor.RunAsync(trial, RunnerOptions.DefaultTimeout, CancellationToken.None).ConfigureAwait(false);
    await Console.Out.WriteLineAsync(Report.Line(result)).ConfigureAwait(false);
    return result.Outcome == TestOutcome.Passed ? 0 : 1;
}

return await TestHost.RunFromMainAsync(args, typeof(Program).Assembly, repositoryRoot: null).ConfigureAwait(false);
