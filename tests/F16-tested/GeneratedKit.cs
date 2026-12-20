using Agni.Core;
using Agni.Fallbacks;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Tested;

internal static class GeneratedKit
{
    public const ulong FixedSeed = 20261219;

    public static GeneratedTestOptions Options { get; } = new() { Seed = FixedSeed, Inputs = 100 };

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F16-tested", "Samples", name);

    public static async Task<GeneratedReport> RunAsync(string source, CancellationToken cancellationToken, GeneratedTestOptions? options = null)
    {
        CoreProgram program = CoreKit.Lower(source, "gen.agni");
        return await GeneratedTests.RunAsync(program, options ?? Options, null, cancellationToken).ConfigureAwait(false);
    }

    public static GeneratedFunctionReport Only(GeneratedReport report, string name) =>
        report.Functions.SingleOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal))
            ?? throw new CheckFailedException($"no report for '{name}'; reports: {string.Join(", ", report.Functions.Select(static f => f.Name))}");

    public static GeneratedFunctionReport Caught(GeneratedReport report, string name, string promise)
    {
        GeneratedFunctionReport function = Only(report, name);
        Check.Equal(GeneratedOutcome.Broken, function.Outcome, name + " outcome (" + function.Reason + ")");
        Check.Contains(promise, function.Message);
        Check.True(function.FailingInput.Count > 0 || function.Call.Length > 0, "the failing input is shown");
        return function;
    }

    public static void Survives(GeneratedReport report, string name)
    {
        GeneratedFunctionReport function = Only(report, name);
        Check.Equal(GeneratedOutcome.Tested, function.Outcome, name + " outcome: " + function.Message + function.Reason);
        Check.Equal(Options.Inputs, function.InputsTried, name + " inputs tried");
    }

    public static async Task<CoreRunResult> RunSavedAsync(string source, GeneratedFunctionReport broken, CancellationToken cancellationToken)
    {
        string name = SavedTest.Name(broken, []);
        string saved = SavedTest.Append(source, name, SavedTest.Body(broken));
        CoreProgram program = CoreKit.Lower(saved, "gen.agni");
        return await CoreInterpreter.RunTestAsync(program, name, TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
    }
}
