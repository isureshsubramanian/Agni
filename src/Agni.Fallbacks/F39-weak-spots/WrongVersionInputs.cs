using Agni.Core;
using Agni.Obligations;

namespace Agni.Fallbacks;

public delegate Task<CoreRunResult> WrongVersionRun(
    CoreProgram program, string function, IReadOnlyList<object> values, bool observeEnsures, CancellationToken cancellationToken);

public sealed record WrongVersionInput(object[] Values, IReadOnlyList<GeneratedInput> Shown);

public sealed record WrongVersionExamples(IReadOnlyList<WrongVersionInput> Inputs, string? FirstResult);

public static class WrongVersionInputs
{
    public static string? DatabaseReason(CoreProgram program, CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(function);
        return DatabaseUse.Of(program).Uses(function.Name) ? DatabaseUse.NotRun : null;
    }

    public static bool CanRun(CoreProgram program, CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(function);
        var reach = new ForeignReach(program);
        return !reach.Reaches(function.Name)
            && function.Promises.All(promise => !reach.Reaches(promise.Helper))
            && program.RangeTypes.All(range => !reach.Reaches(range.Helper));
    }

    public static async Task<WrongVersionExamples> ExamplesAsync(
        CoreProgram program, CoreFunction function, WrongVersionRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var inputs = new List<WrongVersionInput>();
        ExampleFunction examples = await ExampleCases.ForAsync(program, function, new ForeignReach(program), run, inputs, cancellationToken).ConfigureAwait(false);
        return new WrongVersionExamples(inputs, examples.Cases.Count == 0 ? null : examples.Cases[0].Result);
    }

    public static async Task<IReadOnlyList<WrongVersionInput>> GenerateAsync(
        CoreProgram program, CoreFunction function, WrongVersionRun run, Func<bool> exhausted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(exhausted);
        if (function.Parameters.Any(p => ValueMaker.Unsupported(p.Type, program) is not null))
        {
            return [];
        }

        const int count = GeneratedTestOptions.DefaultInputs;
        var maker = new ValueMaker(program, new SplitMix(GeneratedTestOptions.DefaultSeed ^ ExampleCases.NameSeed(function.Name)));
        var limits = new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget };
        (CoreFunction Helper, bool Inherited)[] requires = [.. function.Promises.Concat(function.InheritedPromises)
            .Where(static p => p.Kind == CorePromiseKind.Requires)
            .Select(p => (program.FindFunction(p.Helper)!, function.InheritedPromises.Contains(p)))];
        var inputs = new List<WrongVersionInput>();
        for (int attempt = 0; attempt < count * GeneratedTestOptions.DiscardFactor && inputs.Count < count && !exhausted(); attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int size = 1 + inputs.Count * 99 / (count - 1);
            Generated[] generated;
            try
            {
                generated = [.. function.Parameters.Select(p => maker.Make(p.Type, size,
                    p.RangeShape ?? (p.RangeType is { } name ? new CoreRangeShape(name, []) : null)))];
            }
            catch (CannotGenerateException)
            {
                break;
            }

            object[] values = [.. generated.Select(static value => value.Value!)];
            if (await RangeInputs.MeetsAsync(program, function, values, limits, run, cancellationToken).ConfigureAwait(false)
                && await KeeperInputs.MeetAsync(program, values, limits, cancellationToken).ConfigureAwait(false)
                && await ExampleCases.MeetsAsync(program, requires, values, limits, run, cancellationToken).ConfigureAwait(false))
            {
                inputs.Add(new WrongVersionInput(values, [.. function.Parameters.Select((p, i) => new GeneratedInput(ExampleCases.ShownName(function, p), generated[i].Text))]));
                if (values.Length == 0)
                {
                    break;
                }
            }
        }

        return inputs;
    }
}
