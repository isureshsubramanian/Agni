namespace Agni.Runtime;

internal interface ISharedValue
{
    void MarkShared();

    void EnqueueChildren(Stack<object> pending);
}

public static class CollectionSharing
{
    public static object? Share(object? value)
    {
        if (value is ISharedValue shared)
        {
            shared.MarkShared();
        }

        return value;
    }
}
