namespace Agni.Runtime;

public static class AsyncProgram
{
    public static void Wait(Task main)
    {
        ArgumentNullException.ThrowIfNull(main);
        main.GetAwaiter().GetResult();
    }

    public static long WaitForExitCode(Task<long> main)
    {
        ArgumentNullException.ThrowIfNull(main);
        return main.GetAwaiter().GetResult();
    }
}
