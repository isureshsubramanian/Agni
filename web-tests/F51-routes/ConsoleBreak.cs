using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Agni.Web.Tests.Routes;

internal static class ConsoleBreak
{
    private const uint BreakEvent = 1;

    public static void Send(int processGroup)
    {
        if (!GenerateConsoleCtrlEvent(BreakEvent, (uint)processGroup))
        {
            throw new Win32Exception();
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GenerateConsoleCtrlEvent(uint consoleEvent, uint processGroup);
}
