namespace Agni.Runtime;

public static class AsyncProgram
{
    public static void Wait(Task main)
    {
        ArgumentNullException.ThrowIfNull(main);
        main.GetAwaiter().GetResult();
    }
}
