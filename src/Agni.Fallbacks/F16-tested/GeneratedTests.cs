using Agni.Core;

namespace Agni.Fallbacks;

public enum GeneratedOutcome
{
    Tested,

    Broken,

    NotTested,
}

public sealed record GeneratedInput(string Name, string Text);

public sealed record GeneratedTestOptions
{
    public const ulong DefaultSeed = 1;

    public const int DefaultInputs = 100;

    public const int DiscardFactor = 10;

    public const long DefaultStepBudget = 1_000_000;

    public const int MaxShrinkTries = 2_000;

    public ulong Seed { get; init; } = DefaultSeed;

    public int Inputs { get; init; } = DefaultInputs;

    public long StepBudget { get; init; } = DefaultStepBudget;
}

public sealed record GeneratedFunctionReport(
    string Name,
    GeneratedOutcome Outcome,
    IReadOnlyList<string> Promises,
    int InputsTried,
    int InputsSkipped,
    string Reason)
{
    public IReadOnlyList<GeneratedInput> FailingInput { get; init; } = [];

    public string Message { get; init; } = string.Empty;

    public string Call { get; init; } = string.Empty;

    public IReadOnlyList<string> Setup { get; init; } = [];

    public bool GivesValue { get; init; }

    public CoreRunOutcome StoppedBy { get; init; } = CoreRunOutcome.Stopped;

    public string StopKey { get; init; } = string.Empty;
}

public sealed record GeneratedReport(ulong Seed, int InputsPerFunction, IReadOnlyList<GeneratedFunctionReport> Functions)
{
    public int Tested => Functions.Count(static f => f.Outcome == GeneratedOutcome.Tested);

    public int Broken => Functions.Count(static f => f.Outcome == GeneratedOutcome.Broken);

    public int NotTested => Functions.Count(static f => f.Outcome == GeneratedOutcome.NotTested);
}

public static class GeneratedTests
{
    public static IReadOnlyList<CoreFunction> Candidates(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return [.. program.Functions.Where(f =>
            f.Kind == CoreFunctionKind.Function
            && program.SourceAt(f.Span) == program.Source
            && !f.Name.Contains('$', StringComparison.Ordinal)
            && f.Promises.Concat(f.InheritedPromises).Any(static p => p.Kind == CorePromiseKind.Ensures))];
    }

    public static async Task<GeneratedReport> RunAsync(
        CoreProgram program,
        GeneratedTestOptions options,
        Action<string>? starting,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(options);
        var reports = new List<GeneratedFunctionReport>();
        var reach = new ForeignReach(program);
        foreach (CoreFunction function in Candidates(program))
        {
            starting?.Invoke(program.NameInFile(function));
            ulong seed = unchecked(options.Seed ^ NameSeed(program.NameInFile(function)));
            reports.Add(await TestAsync(program, function, options, seed, reach, cancellationToken).ConfigureAwait(false));
        }

        return new GeneratedReport(options.Seed, options.Inputs, reports);
    }

    private static ulong NameSeed(string name)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in name)
        {
            hash = unchecked((hash ^ c) * 1099511628211UL);
        }

        return hash;
    }

    private static async Task<GeneratedFunctionReport> TestAsync(
        CoreProgram program, CoreFunction function, GeneratedTestOptions options, ulong seed, ForeignReach reach, CancellationToken cancellationToken)
    {
        string[] promises = [.. function.Promises.Concat(function.InheritedPromises).Select(static p => p.Text)];
        string name = program.NameInFile(function);
        GeneratedFunctionReport Skip(string reason) => new(name, GeneratedOutcome.NotTested, promises, 0, 0, reason);

        if (function.Parameters.Any(static p => p.Type.Kind == CoreTypeKind.Seq))
        {
            return Skip(ValueMaker.SequenceInputReason);
        }

        if (!ValueMaker.HasExamples(function))
        {
            return Skip("it works for any type, and inputs for a type parameter are not generated yet");
        }

        if (reach.Reaches(function.Name))
        {
            return Skip("it calls .NET, directly or through another function, and such a call may change things outside the program");
        }

        foreach (CoreLocal parameter in function.Parameters)
        {
            if (ValueMaker.Unsupported(parameter.Type, program) is { } why)
            {
                return Skip(why);
            }
        }

        var random = new SplitMix(seed);
        var maker = new ValueMaker(program, random);
        var limits = new CoreRunLimits { StepBudget = options.StepBudget };
        CorePromise[] requires = [.. function.Promises.Concat(function.InheritedPromises).Where(static p => p.Kind == CorePromiseKind.Requires)];
        int tried = 0;
        int skipped = 0;
        int attempts = 0;
        int most = options.Inputs * GeneratedTestOptions.DiscardFactor;
        while (tried < options.Inputs && attempts < most)
        {
            attempts++;
            int size = 1 + (tried * 99 / Math.Max(1, options.Inputs - 1));
            Generated[] inputs;
            try
            {
                maker.StartInputs();
                inputs = [.. function.Parameters.Select(p => maker.Make(p.Type, size, p.RangeShape ?? (p.RangeType is { } name ? new CoreRangeShape(name, []) : null)))];
            }
            catch (CannotGenerateException cannot)
            {
                return Skip(cannot.Message);
            }

            object[] values = [.. inputs.Select(static i => i.Value!)];
            if (!await RangeInputs.MeetsAsync(program, function, values, limits, cancellationToken).ConfigureAwait(false)
                || !await KeeperInputs.MeetAsync(program, values, limits, cancellationToken).ConfigureAwait(false)
                || !await MeetsAsync(program, function, requires, values, limits, cancellationToken).ConfigureAwait(false))
            {
                skipped++;
                continue;
            }

            tried++;
            CoreRunResult run = await CoreInterpreter
                .CallAsync(program, function.Name, KeeperInputs.CopyAll(values), TextWriter.Null, limits, cancellationToken)
                .ConfigureAwait(false);
            if (run.Outcome != CoreRunOutcome.Finished)
            {
                (Generated[] smallest, string message) = await ShrinkAsync(
                    program, function, requires, inputs, run, limits, cancellationToken).ConfigureAwait(false);
                return Broken(program, function with { Name = name }, promises, tried, skipped, smallest, message) with
                {
                    StoppedBy = run.Outcome,
                    StopKey = StopReason.Key(run.StopMessage),
                };
            }
        }

        if (tried == 0)
        {
            return new GeneratedFunctionReport(name, GeneratedOutcome.NotTested, promises, 0, skipped,
                $"none of the {skipped} generated inputs met its requires lines");
        }

        return new GeneratedFunctionReport(name, GeneratedOutcome.Tested, promises, tried, skipped, string.Empty);
    }

    private static async Task<(Generated[] Inputs, string Message)> ShrinkAsync(
        CoreProgram program, CoreFunction function, CorePromise[] requires, Generated[] failing, CoreRunResult first, CoreRunLimits limits, CancellationToken cancellationToken)
    {
        var shrinker = new Shrinker(program);
        Generated[] current = failing;
        string currentMessage = first.StopMessage ?? "The function did not finish.";
        string key = StopReason.Key(first.StopMessage);
        long steps = 0;
        int tries = 0;
        bool improved = true;
        while (improved)
        {
            improved = false;
            for (int p = 0; p < current.Length && !improved; p++)
            {
                foreach (Generated candidate in shrinker.Candidates(current[p]))
                {
                    if (tries >= GeneratedTestOptions.MaxShrinkTries || steps >= limits.StepBudget)
                    {
                        return (current, currentMessage);
                    }

                    tries++;
                    Generated[] attempt = [.. current.Select((x, i) => i == p ? candidate : x)];
                    object[] values = [.. attempt.Select(static i => i.Value!)];
                    if (!ValueMaker.ConsistentTypes(function, attempt)
                        || !await RangeInputs.MeetsAsync(program, function, values, limits, cancellationToken).ConfigureAwait(false)
                        || !await KeeperInputs.MeetAsync(program, values, limits, cancellationToken).ConfigureAwait(false)
                || !await MeetsAsync(program, function, requires, values, limits, cancellationToken).ConfigureAwait(false))
                    {
                        steps += 1;
                        continue;
                    }

                    CoreRunResult run = await CoreInterpreter
                        .CallAsync(program, function.Name, KeeperInputs.CopyAll(values), TextWriter.Null, limits, cancellationToken)
                        .ConfigureAwait(false);
                    steps += run.Steps + 1;
                    if (run.Outcome == first.Outcome && string.Equals(StopReason.Key(run.StopMessage), key, StringComparison.Ordinal))
                    {
                        current = attempt;
                        currentMessage = run.StopMessage ?? currentMessage;
                        improved = true;
                        break;
                    }
                }
            }
        }

        return (current, currentMessage);
    }

    private static async Task<bool> MeetsAsync(CoreProgram program, CoreFunction function, CorePromise[] requires, object[] values, CoreRunLimits limits, CancellationToken cancellationToken)
    {
        foreach (CorePromise promise in requires)
        {
            CoreRunResult check = await CoreInterpreter
                .CallAsync(program, promise.Helper, function.InheritedPromises.Contains(promise) ? values[1..] : values, TextWriter.Null, limits, cancellationToken)
                .ConfigureAwait(false);
            if (check.Outcome != CoreRunOutcome.Finished || check.Value is not true)
            {
                return false;
            }
        }

        return true;
    }

    private static GeneratedFunctionReport Broken(
        CoreProgram program, CoreFunction function, string[] promises, int tried, int skipped, Generated[] inputs, string message)
    {
        (IReadOnlyList<string> setup, string call) = SavedTest.CallOf(function, inputs, program);
        GeneratedInput[] shown = [.. function.Parameters.Select((p, i) => new GeneratedInput(ShownName(function, p), inputs[i].Text))];
        return new GeneratedFunctionReport(function.Name, GeneratedOutcome.Broken, promises, tried, skipped, string.Empty)
        {
            FailingInput = shown,
            Message = message.TrimEnd('\n'),
            Call = call,
            Setup = setup,
            GivesValue = function.ReturnType != CoreType.Nothing,
        };
    }

    private static string ShownName(CoreFunction function, CoreLocal parameter) =>
        string.Equals(parameter.Name, SavedTest.SelfName, StringComparison.Ordinal) ? SavedTest.ReceiverName(function) : parameter.Name;
}
