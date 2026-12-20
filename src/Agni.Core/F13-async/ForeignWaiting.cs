using System.Reflection;

namespace Agni.Core;

internal static class ForeignWaiting
{
    public static Type Returned(Type answer, CoreWait wait)
    {
        ArgumentNullException.ThrowIfNull(answer);
        bool nothing = answer == typeof(void);
        return wait switch
        {
            CoreWait.Task => nothing ? typeof(Task) : typeof(Task<>).MakeGenericType(answer),
            CoreWait.ValueTask => nothing ? typeof(ValueTask) : typeof(ValueTask<>).MakeGenericType(answer),
            _ => answer,
        };
    }

    public static object? Wait(object? started, CoreWait wait, CancellationToken cancellationToken)
    {
        Task task = wait == CoreWait.ValueTask ? AsTask(started) : started as Task ?? throw new InvalidOperationException("The .NET method gave back no task to wait for.");
        if (!task.IsCompleted)
        {
            try
            {
                task.Wait(cancellationToken);
            }
            catch (AggregateException)
            {
            }
        }

        task.GetAwaiter().GetResult();
        Type type = task.GetType();
        while (type.BaseType is { } parent && !(type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>)))
        {
            type = parent;
        }

        return type.IsGenericType ? type.GetProperty(nameof(Task<int>.Result))!.GetValue(task) : null;
    }

    private static Task AsTask(object? started)
    {
        if (started is null)
        {
            throw new InvalidOperationException("The .NET method gave back no task to wait for.");
        }

        MethodInfo asTask = started.GetType().GetMethod(nameof(ValueTask.AsTask), BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)
            ?? throw new InvalidOperationException("The .NET method gave back a value that cannot be waited for.");
        return (Task)asTask.Invoke(started, BindingFlags.DoNotWrapExceptions, binder: null, [], System.Globalization.CultureInfo.InvariantCulture)!;
    }
}
