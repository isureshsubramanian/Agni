namespace Agni.Core;

public enum CoreRunOutcome
{
    Finished,

    Stopped,

    OutOfSteps,

    TooDeep,

    PackageCall,

    DatabaseCall,

    WebCall,

    FileAccess,
}

public sealed record CoreRunResult(CoreRunOutcome Outcome, int? ExitCode, string? StopMessage, object? Value, long Steps)
{
    public string? TextIndexPromise { get; init; }

    public bool EnsuresFailed { get; init; }
}

public sealed record CoreRunLimits
{
    public static CoreRunLimits Default { get; } = new();

    public long StepBudget { get; init; } = 10_000_000;

    public int MaxCallDepth { get; init; } = 10_000;

    public IReadOnlySet<string>? PassOverLines { get; init; }

    public Action? MainCalled { get; init; }
}

public static partial class CoreInterpreter
{
    private const int StackBytes = 256 * 1024 * 1024;

    public static Task<CoreRunResult> RunMainAsync(
        CoreProgram program,
        TextWriter output,
        CoreRunLimits? limits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        CoreFunction main = program.Main ?? throw new ArgumentException("The program has no 'main' function.", nameof(program));
        return RunAsync(program, main, [], output, limits, isMain: true, observeEnsures: false, cancellationToken);
    }

    public static Task<CoreRunResult> RunTestAsync(
        CoreProgram program,
        string testName,
        TextWriter output,
        CoreRunLimits? limits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        CoreFunction test = program.FindTest(testName) ?? throw new ArgumentException($"There is no test named '{testName}'.", nameof(testName));
        return Agni.Runtime.DatabaseTests.InTestAsync(
            () => RunAsync(program, test, [], output, limits, isMain: false, observeEnsures: false, cancellationToken), cancellationToken);
    }

    public static Task<CoreRunResult> CallAsync(
        CoreProgram program,
        string functionName,
        IReadOnlyList<object> arguments,
        TextWriter output,
        CoreRunLimits? limits,
        CancellationToken cancellationToken) =>
        CallAsync(program, functionName, arguments, output, limits, false, cancellationToken);

    public static Task<CoreRunResult> CallAsync(
        CoreProgram program,
        string functionName,
        IReadOnlyList<object> arguments,
        TextWriter output,
        CoreRunLimits? limits,
        bool observeEnsures,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(arguments);
        CoreFunction function = program.FindFunction(functionName)
            ?? throw new ArgumentException($"There is no function named '{functionName}'.", nameof(functionName));
        if (arguments.Count != function.Parameters.Count)
        {
            throw new ArgumentException(
                $"'{functionName}' takes {function.Parameters.Count} arguments, but {arguments.Count} were given.",
                nameof(arguments));
        }

        return RunAsync(program, function, [.. arguments], output, limits, isMain: false, observeEnsures, cancellationToken);
    }

    public static CoreRunResult EvaluateBooleanHelper(CoreProgram program, CoreFunction helper, long[] arguments, int stepBudget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(helper);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentOutOfRangeException.ThrowIfNegative(stepBudget);
        if (helper.ReturnType != CoreType.Bool || arguments.Length != helper.Parameters.Count)
        {
            throw new ArgumentException("Expected a Boolean helper and its arguments.", nameof(helper));
        }

        var limits = new CoreRunLimits { StepBudget = stepBudget, MaxCallDepth = 64 };
        return new CoreMachine(program, TextWriter.Null, limits, cancellationToken, countExpressions: true).Run(helper, [.. arguments.Select(static value => (object)value)], isMain: false);
    }

    private static async Task<CoreRunResult> RunAsync(
        CoreProgram program,
        CoreFunction function,
        object?[] arguments,
        TextWriter output,
        CoreRunLimits? limits,
        bool isMain,
        bool observeEnsures,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();
        var machine = new CoreMachine(program, output, limits ?? CoreRunLimits.Default, cancellationToken);
        var done = new TaskCompletionSource<CoreRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(
            () =>
            {
                try
                {
                    done.SetResult(machine.Run(function, arguments, isMain, observeEnsures));
                }
                catch (OperationCanceledException canceled)
                {
                    done.SetCanceled(canceled.CancellationToken);
                }
                catch (Exception failure) when (failure is not OutOfMemoryException)
                {
                    done.SetException(failure);
                }
            },
            StackBytes)
        {
            IsBackground = true,
            Name = "Agni reference interpreter",
        };
        thread.Start();
        CoreRunResult result = await done.Task.ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }
}
