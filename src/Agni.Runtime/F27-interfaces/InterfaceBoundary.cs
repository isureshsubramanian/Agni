using System.Reflection;

namespace Agni.Runtime;

public interface IAgniRangeBoundary
{
    void ValidateRanges();
}

public static class InterfaceBoundary
{
    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    public static object? CopyReceiver(object? receiver) => receiver is IAgniData ? Clone.Invoke(receiver, null) : receiver;

    public static void Validate(object? value)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var waiting = new Stack<object?>();
        waiting.Push(value);
        while (waiting.TryPop(out object? current))
        {
            if (current is null || !visited.Add(current))
            {
                continue;
            }

            if (current is IAgniRangeBoundary record)
            {
                record.ValidateRanges();
            }

            if (TextBoundary.Describe(current) is { } node)
            {
                for (int i = node.Items.Count - 1; i >= 0; i--)
                {
                    waiting.Push(node.Items[i]);
                }
            }
        }
    }
}
