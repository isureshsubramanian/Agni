using Agni.Runtime;

namespace Agni.Tests;

internal sealed class GivenSequence<T>(IEnumerable<T> items) : AgniSequence<T>
{
    protected override AgniSequence<T> Restart() => this;

    protected override IEnumerator<T> CreateEnumerator() => items.GetEnumerator();
}

internal static class GivenSequence
{
    public static object Of(Type item, params object?[] items)
    {
        Array typed = Array.CreateInstance(item, items.Length);
        for (int i = 0; i < items.Length; i++)
        {
            typed.SetValue(items[i], i);
        }

        return Activator.CreateInstance(typeof(GivenSequence<>).MakeGenericType(item), [typed])!;
    }
}
