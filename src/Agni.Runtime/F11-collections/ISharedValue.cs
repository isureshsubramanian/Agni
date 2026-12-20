namespace Agni.Runtime;

internal interface ISharedValue
{
    void MarkShared();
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
