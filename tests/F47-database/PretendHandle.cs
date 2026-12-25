namespace SQLitePCL;

internal sealed class PretendHandle
{
    private int interrupts;

    internal int Interrupts => Volatile.Read(ref interrupts);

    internal void Interrupt() => Interlocked.Increment(ref interrupts);
}
