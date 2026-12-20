namespace Agni.Core;

public delegate CoreRunResult CoreScreenCall(string functionName, IReadOnlyList<object> arguments, long stepBudget);

public static partial class CoreInterpreter
{
    public static Task<TResult> ScreenAsync<TResult>(CoreProgram program, Func<CoreScreenCall, TResult> work, CancellationToken cancellationToken) =>
        ScreenAsync(program, null, work, cancellationToken);

    public static async Task<TResult> ScreenAsync<TResult>(CoreProgram program, IReadOnlySet<string>? passOverLines, Func<CoreScreenCall, TResult> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(work);
        cancellationToken.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(
            () =>
            {
                try
                {
                    done.SetResult(work(Call));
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
            Name = "Agni reference interpreter (screen)",
        };
        thread.Start();
        return await done.Task.ConfigureAwait(false);

        CoreRunResult Call(string functionName, IReadOnlyList<object> arguments, long stepBudget)
        {
            CoreFunction function = program.FindFunction(functionName)
                ?? throw new ArgumentException($"There is no function named '{functionName}'.", nameof(functionName));
            if (arguments.Count != function.Parameters.Count)
            {
                throw new ArgumentException(
                    $"'{functionName}' takes {function.Parameters.Count} arguments, but {arguments.Count} were given.",
                    nameof(arguments));
            }

            var limits = new CoreRunLimits { StepBudget = Math.Max(1, stepBudget), PassOverLines = passOverLines };
            return new CoreMachine(program, TextWriter.Null, limits, cancellationToken).Run(function, [.. arguments], isMain: false);
        }
    }
}
