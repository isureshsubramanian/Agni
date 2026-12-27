using Agni.Core;
using Agni.Obligations;
using Agni.Runtime;

namespace Agni.Fallbacks;

public enum GeneratedOutcome
{
    Tested,

    Broken,

    NotTested,

    TooSlow,
}

public sealed record GeneratedInput(string Name, string Text);

public sealed record GeneratedTestOptions
{
    public const ulong DefaultSeed = 1;

    public const int DefaultInputs = 100;

    public const int DiscardFactor = 10;

    public Func<IReadOnlyList<GeneratedFunctionReport>, Task>? FirstRoundDone { get; init; }

    public const long DefaultStepBudget = 1_000_000;

    public const int MaxShrinkTries = 2_000;

    public ulong Seed { get; init; } = DefaultSeed;

    public int Inputs { get; init; } = DefaultInputs;

    public long StepBudget { get; init; } = DefaultStepBudget;

    public Action? MainCalled { get; init; }

    public bool RetryRejectedRequirements { get; init; }

    public Action<int, int>? InputProgress { get; init; }
}

public sealed record GeneratedFunctionReport(
    string Name,
    GeneratedOutcome Outcome,
    IReadOnlyList<string> Promises,
    int InputsTried,
    int InputsSkipped,
    string Reason)
{
    public string InputRules { get; init; } = "its type rules";

    public int PackageSkipped { get; init; }

    public int DepthSkipped { get; init; }

    public int? InputsWithJsonError { get; init; }

    public string JsonErrorNote { get; init; } = string.Empty;

    public IReadOnlyList<GeneratedInput> FailingInput { get; init; } = [];

    public string Message { get; init; } = string.Empty;

    public string Call { get; init; } = string.Empty;

    public IReadOnlyList<string> Setup { get; init; } = [];

    public bool GivesValue { get; init; }

    public CoreRunOutcome StoppedBy { get; init; } = CoreRunOutcome.Stopped;

    public string StopKey { get; init; } = string.Empty;

    public string? TwinBody { get; init; }

    public string? SaveProblem { get; init; }

    public string? TwinSource { get; init; }

    public string Target { get; init; } = Name;

    public int SlowInputs { get; init; }

    public int SlowInput { get; init; }

    public bool NothingChecked => Outcome == GeneratedOutcome.TooSlow && SlowInputs >= InputsTried;
}

public sealed record GeneratedReport(ulong Seed, int InputsPerFunction, IReadOnlyList<GeneratedFunctionReport> Functions)
{
    public int Tested => Functions.Count(static f => f.Outcome == GeneratedOutcome.Tested);

    public int Broken => Functions.Count(static f => f.Outcome == GeneratedOutcome.Broken);

    public int NotTested => Functions.Count(static f => f.Outcome == GeneratedOutcome.NotTested);

    public int TooSlow => Functions.Count(static f => f.Outcome == GeneratedOutcome.TooSlow);

    public bool Fails => Broken > 0 || Functions.Any(static f => f.NothingChecked);
}

public static partial class GeneratedTests
{
    private const int RetryAttemptFactor = 20;

    public static IReadOnlyList<CoreFunction> Candidates(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return [.. program.Functions.Where(f =>
            f.Kind == CoreFunctionKind.Function
            && (TwinPromises.SimpleOf(program, f) is not null || HasGeneratedChecks(program, f)))];
    }

    private static bool HasGeneratedChecks(CoreProgram program, CoreFunction function) =>
        program.SourceAt(function.Span) == program.Source
        && !function.Name.Contains('$', StringComparison.Ordinal)
        && (Verifier.RangeFitsOf(function).Any()
            || function.Promises.Concat(function.InheritedPromises).Any(p => p.Kind == CorePromiseKind.Ensures
                || program.FindFunction(p.Helper) is { } helper && Verifier.RangeFitsOf(helper).Any()));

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
        VerificationReport? verified = null;
        async Task<VerificationReport> VerifyProgramAsync() =>
            verified ??= await Diagnostics.DeepWork.RunAsync(() => Verifier.Verify(program, cancellationToken), cancellationToken).ConfigureAwait(false);
        var again = new List<(int At, CoreFunction Function, CoreFunction? Simple, ulong Seed, long Work)>();
        long firstWork = 0;
        void Note(CoreFunction function, CoreFunction? simple, ulong seed)
        {
            if (reports[^1].Outcome is not GeneratedOutcome.Broken && function.Parameters.Any(p => JsonNeeds.Of(program).CanHoldError(p.Type)))
            {
                again.Add((reports.Count - 1, function, simple, seed, firstWork));
            }

            firstWork = 0;
        }

        foreach (CoreFunction function in Candidates(program))
        {
            if (HasGeneratedChecks(program, function))
            {
                string name = program.NameInFile(function);
                starting?.Invoke(name);
                reports.Add(await TestAsync(program, function, null, options, unchecked(options.Seed ^ NameSeed(name)), reach, VerifyProgramAsync, null, cancellationToken, worked: steps => firstWork += steps).ConfigureAwait(false)
                    with { Target = function.Name });
                Note(function, null, unchecked(options.Seed ^ NameSeed(name)));
            }

            if (TwinPromises.SimpleOf(program, function) is { } simple)
            {
                starting?.Invoke(function.Name);
                reports.Add(await TestAsync(program, function, simple, options, unchecked(options.Seed ^ NameSeed(function.Name)), reach, VerifyProgramAsync, null, cancellationToken, worked: steps => firstWork += steps).ConfigureAwait(false)
                    with { Target = function.Name });
                Note(function, simple, unchecked(options.Seed ^ NameSeed(function.Name)));
            }
        }

        if (again.Count > 0 && options.FirstRoundDone is { } done)
        {
            await done(reports).ConfigureAwait(false);
        }

        long workLeft = MostSecondRoundWork;
        for (int i = 0; i < again.Count; i++)
        {
            (int at, CoreFunction function, CoreFunction? simple, ulong seed, long before) = again[i];
            try
            {
                starting?.Invoke(simple is null ? program.NameInFile(function) : function.Name);
                RealErrors errors = await RealErrors.ForAsync(program, cancellationToken).ConfigureAwait(false);
                if (errors.Errors.Count == 0)
                {
                    reports[at] = WithoutError(program, function, reports[at], "no JsonError could be made with this version of .NET");
                    continue;
                }

                GeneratedFunctionReport second = await TestAsync(program, function, simple, options, unchecked(seed + 1), reach, VerifyProgramAsync, errors, cancellationToken, Math.Min(workLeft / (again.Count - i), Math.Max(LeastSecondRoundWork, before / 2)), used => workLeft = Math.Max(0, workLeft - used)).ConfigureAwait(false);
                reports[at] = Together(reports[at], second with { Target = function.Name });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                foreach ((int late, CoreFunction missed, _, _, _) in again.Skip(i))
                {
                    reports[late] = WithoutError(program, missed, reports[late], "the time limit ran out");
                }

                break;
            }
        }

        return new GeneratedReport(options.Seed, options.Inputs, reports);
    }

    private const string OutOfWork = "the limit for the work with JsonErrors was reached before an input with a JsonError met every rule";

    private const long MostSecondRoundWork = 75_000_000;

    private const long LeastSecondRoundWork = 2_000_000;

    private static GeneratedFunctionReport WithoutError(CoreProgram program, CoreFunction function, GeneratedFunctionReport report, string note)
    {
        bool needsError = report.Outcome == GeneratedOutcome.NotTested
            && function.Parameters.Any(p => ValueMaker.Unsupported(p.Type, program) is not null)
            && function.Parameters.All(p => ValueMaker.Unsupported(p.Type, program, withErrors: true) is null);
        return report with { InputsWithJsonError = 0, JsonErrorNote = note, Reason = needsError ? "every input needs a JsonError, and none was tried because " + note : report.Reason };
    }

    private static GeneratedFunctionReport Together(GeneratedFunctionReport first, GeneratedFunctionReport second)
    {
        if (second.Outcome == GeneratedOutcome.Broken || (first.Outcome == GeneratedOutcome.NotTested && second.Outcome == GeneratedOutcome.NotTested))
        {
            return second;
        }

        bool useFirst = first.Outcome == GeneratedOutcome.TooSlow || (first.Outcome == GeneratedOutcome.Tested && second.Outcome != GeneratedOutcome.TooSlow);
        int held = second.InputsWithJsonError ?? 0;
        return (useFirst ? first : second) with
        {
            InputsTried = first.InputsTried + second.InputsTried,
            InputsSkipped = first.InputsSkipped + second.InputsSkipped,
            PackageSkipped = first.PackageSkipped + second.PackageSkipped,
            DepthSkipped = first.DepthSkipped + second.DepthSkipped,
            SlowInputs = first.SlowInputs + second.SlowInputs,
            SlowInput = useFirst ? first.SlowInput : first.InputsTried + second.SlowInput,
            InputRules = second.InputRules.Length > first.InputRules.Length ? second.InputRules : first.InputRules,
            InputsWithJsonError = held,
            JsonErrorNote = held == 0 ? second.Reason : string.Empty,
        };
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
        CoreProgram program, CoreFunction function, CoreFunction? simple, GeneratedTestOptions options, ulong seed, ForeignReach reach, Func<Task<VerificationReport>> verifyProgram, RealErrors? errors, CancellationToken cancellationToken, long mostWork = long.MaxValue, Action<long>? worked = null)
    {
        string[] promises = simple is null ? [.. function.Promises.Concat(function.InheritedPromises).Select(static p => p.Text)]
            : ["same answers as " + simple.Name];
        string name = simple is null ? program.NameInFile(function) : function.Name;
        string? twinSource = simple is null ? null : program.SourceAt(function.Span).Path;
        GeneratedFunctionReport Skip(string reason) => new(name, GeneratedOutcome.NotTested, promises, 0, 0, reason) { TwinSource = twinSource };

        if (reach.UsesHandle(function.Name))
        {
            return Skip(HandleUse.NotRun);
        }

        if (simple is not null && (TwinReplay.Unsupported(simple, reach) is { } ||
            !TwinReplay.SupportsReturnEquality(program, function, compareCollections: true)
            || function.Parameters.Any(p => p.Kind == CoreLocalKind.MutParameter && !TwinReplay.SupportsEquality(program, p.Type, compareCollections: true))))
        {
            return Skip(TwinReplay.Unsupported(simple, reach) ?? TwinReplay.UnsupportedEquality);
        }

        if (function.Parameters.Any(static p => p.Type.Kind == CoreTypeKind.Seq))
        {
            return Skip(ValueMaker.SequenceInputReason);
        }

        if (!ValueMaker.HasExamples(function))
        {
            return Skip("it works for any type, and inputs for a type parameter are not generated yet");
        }

        if (reach.Reaches(function.Name) || function.Promises.Concat(function.InheritedPromises)
            .Any(p => p.Kind == CorePromiseKind.Requires && reach.Reaches(p.Helper)))
        {
            return Skip(reach.Why(function.Name));
        }

        foreach (CoreLocal parameter in function.Parameters)
        {
            if (ValueMaker.Unsupported(parameter.Type, program, errors is not null) is { } why)
            {
                return Skip(why);
            }
        }

        var random = new SplitMix(seed);
        var maker = new ValueMaker(program, random) { Errors = errors, WrittenNumbers = WrittenNumbers(program, function) };
        bool hasRangeMembers = maker.HasRangeMembers(function);
        var limits = new CoreRunLimits { StepBudget = options.StepBudget, MainCalled = options.MainCalled };
        CorePromise[] requires = [.. function.Promises.Concat(function.InheritedPromises).Where(static p => p.Kind == CorePromiseKind.Requires)];
        string inputRules = requires.Length > 0 ? "its requires lines or type rules" : "its type rules";
        bool requiresAny = requires.Length > 0;
        int tried = 0;
        int withError = 0;
        long work = 0;
        bool outOfWork = false;
        void Spend(long steps)
        {
            work += steps;
            worked?.Invoke(steps);
        }

        int depthSkipped = 0;
        int rejectedRequirements = 0;
        int skipped = 0;
        int attempts = 0;
        bool incomplete = false;
        int packageSkips = 0;
        int most = function.Parameters.Count == 0 ? 1 : options.Inputs * GeneratedTestOptions.DiscardFactor;
        long retryLimit = (long)options.Inputs * RetryAttemptFactor;
        bool[] collections = [.. function.Parameters.Select(p => ValueMaker.IsCollection(p.Type) && (requiresAny || p.RangeShape is not null || p.RangeType is not null))];
        var metLengths = new List<int?[]>();
        List<int?[]> explicitLengths = ExplicitLengths(program, function, requires, out int? exceededLimit);
        RepeatTarget[] repeatTargets = RepeatTargets(program, function, explicitLengths);
        int?[][] largeTextPlans = [.. explicitLengths.Where(plan => plan.Where((length, i) =>
            length > MostOrdinaryLength && function.Parameters[i].Type.Kind == CoreTypeKind.Text).Any())];
        int[] textSlots = [.. Enumerable.Range(0, function.Parameters.Count).Where(i =>
            function.Parameters[i].Type.Kind == CoreTypeKind.Text && largeTextPlans.Any(plan => plan[i] > MostOrdinaryLength))];
        var acceptedTextPlans = new List<int?[]>();
        int nextLength = 0;
        bool lengthUnavailable = false;
        int slowInputs = 0;
        GeneratedFunctionReport? slow = null;
        while (nextLength < explicitLengths.Count || (tried < options.Inputs && (attempts < most
            || (attempts < retryLimit && options.RetryRejectedRequirements && exceededLimit is null && !lengthUnavailable
                && function.Parameters.Count > 0 && rejectedRequirements > attempts / 2))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (work >= mostWork && attempts + nextLength > 0)
            {
                outOfWork = true;
                break;
            }

            bool explicitLength = nextLength < explicitLengths.Count;
            if (!explicitLength)
            {
                attempts++;
            }

            int size = 1 + (Math.Min(tried, options.Inputs) * 99 / Math.Max(1, options.Inputs - 1));
            int?[] lengths = explicitLength ? explicitLengths[nextLength++] : PlanLengths(random, collections, metLengths, skipped > tried);
            if (!explicitLength && largeTextPlans.Length > 0 && attempts % 2 == 0)
            {
                lengths = (int?[])lengths.Clone();
                int?[] textPlan = acceptedTextPlans.Count > 0
                    ? acceptedTextPlans[random.Below(acceptedTextPlans.Count)]
                    : largeTextPlans[(attempts / 2 - 1) % largeTextPlans.Length];
                foreach (int slot in textSlots)
                {
                    lengths[slot] = textPlan[slot];
                }
            }

            int repeat = attempts / RepeatInterval;
            RepeatTarget? target = !explicitLength && repeatTargets.Length > 0 && attempts % RepeatInterval == RepeatInterval - 1
                ? repeatTargets[repeat % repeatTargets.Length] : null;
            if (target is { Plans.Length: > 0 })
            {
                int?[] plan = target.Plans[repeat / repeatTargets.Length % target.Plans.Length];
                lengths = [.. lengths.Select((length, i) => plan[i] ?? length)];
            }

            Generated[] inputs;
            var rangeBudget = hasRangeMembers ? new RangeInputs.CollectionBudget(limits.StepBudget) : null;
            try
            {
                inputs = await maker.MakeInputsAsync(function, size, rangeBudget, lengths, cancellationToken).ConfigureAwait(false);
            }
            catch (CannotGenerateException cannot)
            {
                if (withError > 0)
                {
                    break;
                }

                return Skip(cannot.Message);
            }

            if (target is { } selected)
            {
                RepeatItems(inputs, selected, repeat / repeatTargets.Length, lengths);
            }

            if (rangeBudget is { Exhausted: true })
            {
                skipped++;
                continue;
            }

            if (explicitLength && inputs.Where((input, i) => lengths[i] is int wanted && InputLength(input) != wanted).Any())
            {
                lengthUnavailable = true;
                skipped++;
                continue;
            }

            bool holdsError = errors is not null && inputs.Any(RealErrors.Holds);
            if (errors is not null && !holdsError && tried - withError >= options.Inputs / 4 && attempts < most / 2)
            {
                continue;
            }

            object[] values = [.. inputs.Select(static i => i.Value!)];
            if (!await RangeInputs.MeetsAsync(program, function, values, limits, null, rangeBudget, cancellationToken).ConfigureAwait(false)
                || !await KeeperInputs.MeetAsync(program, values, limits, cancellationToken).ConfigureAwait(false))
            {
                skipped++;
                continue;
            }

            CoreRunResult? rejected = await FirstFailedRequirementAsync(program, function, requires, values, limits, cancellationToken, Spend).ConfigureAwait(false);
            if (rejected?.Outcome == CoreRunOutcome.PackageCall)
            {
                packageSkips++;
                continue;
            }

            if (rejected?.Outcome == CoreRunOutcome.TooDeep)
            {
                options.InputProgress?.Invoke(tried, ++depthSkipped);
                continue;
            }

            if (rejected is not null && (simple is not null || !IsRangeStop(rejected)))
            {
                if (!explicitLength && rejected.Outcome == CoreRunOutcome.Finished)
                {
                    rejectedRequirements++;
                }

                skipped++;
                continue;
            }

            CoreRunResult run = rejected ?? await RunInputAsync(program, function, simple, KeeperInputs.CopyAll(values), limits, cancellationToken).ConfigureAwait(false);
            Spend(run.Steps);
            if (run.Outcome == CoreRunOutcome.PackageCall)
            {
                packageSkips++;
                continue;
            }

            if (run.Outcome == CoreRunOutcome.TooDeep)
            {
                options.InputProgress?.Invoke(tried, ++depthSkipped);
                continue;
            }

            if (simple is not null && run.Outcome == CoreRunOutcome.OutOfSteps)
            {
                incomplete = true;
                skipped++;
                continue;
            }

            if (simple is null && run.Outcome == CoreRunOutcome.OutOfSteps
                && Verifier.IsCompletelyProved(program, function, await verifyProgram().ConfigureAwait(false)))
            {
                incomplete = true;
                skipped++;
                continue;
            }

            withError += holdsError ? 1 : 0;
            tried++;
            options.InputProgress?.Invoke(tried, depthSkipped);
            if (largeTextPlans.Length > 0 && textSlots.Any(slot => lengths[slot] > MostOrdinaryLength))
            {
                acceptedTextPlans.Add(lengths);
            }

            if (collections.Any(static c => c))
            {
                metLengths.Add([.. inputs.Select((input, i) => collections[i] && input.Parts.Count <= MostOrdinaryLength ? input.Parts.Count : (int?)null)]);
            }

            if (run.Outcome == CoreRunOutcome.OutOfSteps)
            {
                slowInputs++;
                if (slow is null)
                {
                    (Generated[] slowest, _) = await ShrinkAsync(errors,
                        program, function, simple, requires, inputs, run, limits, Spend, cancellationToken).ConfigureAwait(false);
                    slow = Broken(program, function with { Name = name }, promises, tried, skipped, slowest, SlowMessage(options.StepBudget)) with
                    {
                        Outcome = GeneratedOutcome.TooSlow,
                        StoppedBy = run.Outcome,
                        SlowInput = tried,
                    };
                }

                continue;
            }

            if (run.Outcome != CoreRunOutcome.Finished)
            {
                (Generated[] smallest, string message) = await ShrinkAsync(errors,
                    program, function, simple, requires, inputs, run, limits, Spend, cancellationToken).ConfigureAwait(false);
                string difference = simple is null ? message : message.Split('\n', 2)[1];
                string? saveProblem = simple is null ? null : SavedTest.TwinSaveProblem(program, function);
                return Broken(program, function with { Name = name }, promises, tried, skipped, smallest, difference) with
                {
                    StoppedBy = run.Outcome,
                    StopKey = InputStopKey(message, simple),
                    TwinSource = twinSource,
                    TwinBody = simple is null || saveProblem is not null ? null : SavedTest.TwinBody(program, function, simple, smallest, difference),
                    SaveProblem = saveProblem,
                    PackageSkipped = packageSkips,
                    DepthSkipped = depthSkipped,
                };
            }
        }

        if (slow is not null)
        {
            return slow with
            {
                InputsTried = tried,
                InputsSkipped = skipped,
                SlowInputs = slowInputs,
                InputsWithJsonError = errors is null ? null : withError,
                InputRules = inputRules,
                PackageSkipped = packageSkips,
                DepthSkipped = depthSkipped,
            };
        }

        if (exceededLimit is not null || lengthUnavailable)
        {
            string reason = exceededLimit is int cap ? "a requires length exceeds the generation limit of " + cap.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "an exact size requested by a requires line could not be generated";
            return new GeneratedFunctionReport(name, GeneratedOutcome.NotTested, promises, tried, skipped, reason) { InputsWithJsonError = errors is null ? null : withError, TwinSource = twinSource, PackageSkipped = packageSkips, DepthSkipped = depthSkipped };
        }

        if (tried == 0 && outOfWork)
        {
            return Skip(OutOfWork);
        }

        if (tried == 0)
        {
            return new GeneratedFunctionReport(name, GeneratedOutcome.NotTested, promises, 0, skipped,
                incomplete ? (simple is not null
                    ? "neither version could be compared to completion on a generated input"
                    : "every generated input exceeded the reference interpreter's budget of " + options.StepBudget.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " steps")
                    : depthSkipped > 0 && skipped == 0 && packageSkips == 0 ? "no generated input completed"
                    : packageSkips > 0 && skipped == 0 ? $"all {packageSkips} generated inputs reached package code, which the checker does not run"
                    : packageSkips > 0 ? $"no generated input could be run: {skipped} did not meet {inputRules} and {packageSkips} reached package code, which the checker does not run"
                    : $"none of the {skipped} generated inputs met {inputRules}") { TwinSource = twinSource, PackageSkipped = packageSkips, DepthSkipped = depthSkipped };
        }

        return new GeneratedFunctionReport(name, GeneratedOutcome.Tested, promises, tried, skipped, outOfWork && withError == 0 ? OutOfWork : string.Empty) { InputsWithJsonError = errors is null ? null : withError, TwinSource = twinSource, InputRules = inputRules, PackageSkipped = packageSkips, DepthSkipped = depthSkipped };
    }

    private static long[] WrittenNumbers(CoreProgram program, CoreFunction function)
    {
        IEnumerable<CoreFunction> parts = [function, .. function.Promises.Select(p => program.FindFunction(p.Helper)).OfType<CoreFunction>()];
        var numbers = new List<long>();
        foreach (long value in parts.SelectMany(static f => Replay.Statements(f.Body)).SelectMany(ValueMaker.Constants).Select(static c => c.Value).OfType<long>())
        {
            foreach (long near in (long[])[value, value == long.MinValue ? value : value - 1, value == long.MaxValue ? value : value + 1])
            {
                if (!numbers.Contains(near))
                {
                    numbers.Add(near);
                }
            }
        }

        return [.. numbers];
    }

    private static int?[] PlanLengths(SplitMix random, bool[] collections, List<int?[]> met, bool struggling)
    {
        if (!struggling || !collections.Any(static c => c))
        {
            return new int?[collections.Length];
        }

        if (met.Count > 0 && random.Below(4) != 0)
        {
            return met[random.Below(met.Count)];
        }

        return [.. collections.Select(c => c ? random.Below(MostPlannedLength + 1) : (int?)null)];
    }

    private const int MostPlannedLength = 10;

    private static async Task<CoreRunResult> RunInputAsync(CoreProgram program, CoreFunction function, CoreFunction? simple,
        object[] values, CoreRunLimits limits, CancellationToken cancellationToken)
    {
        if (simple is null)
        {
            return await CoreInterpreter.CallAsync(program, function.Name, values, TextWriter.Null, limits, cancellationToken).ConfigureAwait(false);
        }

        TwinRun run = await TwinReplay.CompareAsync(program, function, simple, values, limits, cancellationToken, compareCollections: true).ConfigureAwait(false);
        return run.Difference is { } difference
            ? new CoreRunResult(CoreRunOutcome.Stopped, null, (run.Compared ? "assert failed" : run.StopKey) + "\n" + difference, null, run.Steps)
            : new CoreRunResult(run.Compared ? CoreRunOutcome.Finished
                : run.Fast.Outcome == CoreRunOutcome.TooDeep || run.Simple.Outcome == CoreRunOutcome.TooDeep
                    ? CoreRunOutcome.TooDeep : CoreRunOutcome.OutOfSteps, null, null, null, run.Steps);
    }

    private static async Task<(Generated[] Inputs, string Message)> ShrinkAsync(
        RealErrors? errors, CoreProgram program, CoreFunction function, CoreFunction? simple, CorePromise[] requires, Generated[] failing, CoreRunResult first, CoreRunLimits limits, Action<long> worked, CancellationToken cancellationToken)
    {
        var shrinker = new Shrinker(program, errors);
        Generated[] current = failing;
        string currentMessage = first.StopMessage ?? "The function did not finish.";
        string key = InputStopKey(first.StopMessage, simple);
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
                        || !await RangeInputs.MeetsAsync(program, function, values, limits, null, new RangeInputs.CollectionBudget(limits.StepBudget), cancellationToken).ConfigureAwait(false)
                        || !await KeeperInputs.MeetAsync(program, values, limits, cancellationToken).ConfigureAwait(false))
                    {
                        steps += 1;
                        continue;
                    }

                    CoreRunResult? rejected = await FirstFailedRequirementAsync(program, function, requires, values, limits, cancellationToken, errors is null ? null : checkedSteps => steps += checkedSteps).ConfigureAwait(false);
                    if (rejected is not null && (simple is not null || !IsRangeStop(rejected)))
                    {
                        steps += 1;
                        continue;
                    }

                    CoreRunResult run = rejected ?? await RunInputAsync(program, function, simple, KeeperInputs.CopyAll(values), limits, cancellationToken).ConfigureAwait(false);
                    steps += run.Steps + 1;
                    worked(run.Steps);
                    if (run.Outcome == first.Outcome && string.Equals(InputStopKey(run.StopMessage, simple), key, StringComparison.Ordinal))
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

    private static string InputStopKey(string? message, CoreFunction? simple) =>
        simple is null ? StopReason.Key(message) : message?.Split('\n', 2)[0] ?? string.Empty;

    private static bool IsRangeStop(CoreRunResult result) =>
        result.Outcome == CoreRunOutcome.Stopped
        && result.StopMessage?.StartsWith(ProgramStop.Prefix + "a value does not fit ", StringComparison.Ordinal) == true;

    private static async Task<CoreRunResult?> FirstFailedRequirementAsync(CoreProgram program, CoreFunction function, CorePromise[] requires, object[] values, CoreRunLimits limits, CancellationToken cancellationToken, Action<long>? worked = null)
    {
        foreach (CorePromise promise in requires)
        {
            CoreRunResult check = await CoreInterpreter
                .CallAsync(program, promise.Helper, function.InheritedPromises.Contains(promise) ? values[1..] : values, TextWriter.Null, limits, cancellationToken)
                .ConfigureAwait(false);
            worked?.Invoke(check.Steps);
            if (check.Outcome != CoreRunOutcome.Finished || check.Value is not true)
            {
                return check;
            }
        }

        return null;
    }

    private static GeneratedFunctionReport Broken(
        CoreProgram program, CoreFunction function, string[] promises, int tried, int skipped, Generated[] inputs, string message)
    {
        (IReadOnlyList<string> setup, string call) = SavedTest.CallOf(function, inputs, program);
        GeneratedInput[] shown = [.. function.Parameters.Select((p, i) => new GeneratedInput(ShownName(function, p), ShownText(inputs[i].Text)))];
        return new GeneratedFunctionReport(function.Name, GeneratedOutcome.Broken, promises, tried, skipped, string.Empty)
        {
            FailingInput = shown,
            Message = message.TrimEnd('\n'),
            Call = call,
            Setup = setup,
            GivesValue = function.ReturnType != CoreType.Nothing,
        };
    }

    public static string SlowMessage(long budget) =>
        "The reference interpreter used up its budget of " + budget.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
        + " steps on this input, so it was not checked. A compiled 'agni test' run has no step budget. Look for a loop that runs too long or never ends.";

    private const int MostShownInputCharacters = 200;

    private static string ShownText(string text) =>
        text.Length <= MostShownInputCharacters
            ? text
            : string.Concat(text.AsSpan(0, MostShownInputCharacters / 2), "... (cut short)");

    private static string ShownName(CoreFunction function, CoreLocal parameter) =>
        string.Equals(parameter.Name, SavedTest.SelfName, StringComparison.Ordinal) ? SavedTest.ReceiverName(function) : parameter.Name;
}
