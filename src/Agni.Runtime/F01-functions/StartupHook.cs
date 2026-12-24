using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

[SuppressMessage("Design", "CA1050:Declare types in namespaces", Justification = ".NET looks for StartupHook in the global namespace.")]
internal static partial class StartupHook
{
    public static void Initialize()
    {
        string? command = Environment.GetEnvironmentVariable("AGNI_COMMAND_PROCESS");
        if (command is null)
        {
            return;
        }

        int colon = command.IndexOf(':');
        int suffix = command.IndexOf(':', colon + 1);
        int end = suffix < 0 ? command.Length : suffix;
        int pid = int.Parse(command.AsSpan(0, colon), CultureInfo.InvariantCulture);
        long started = long.Parse(command.AsSpan(colon + 1, end - colon - 1), CultureInfo.InvariantCulture);
        Environment.SetEnvironmentVariable("AGNI_COMMAND_PROCESS", suffix < 0 ? null : command[(suffix + 1)..]);
        string? hooks = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS");
        int separator = hooks?.IndexOf(Path.PathSeparator) ?? -1;
        Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", separator < 0 ? null : hooks![(separator + 1)..]);

        bool directParent = !OperatingSystem.IsWindows() && GetParentProcessId() == pid;
        new Thread(() => Watch(pid, started, directParent)) { IsBackground = true }.Start();
    }

    private static void Watch(int pid, long started, bool directParent)
    {
        if (directParent)
        {
            while (GetParentProcessId() == pid)
            {
                Thread.Sleep(200);
            }
        }
        else
        {
            try
            {
                using Process parent = Process.GetProcessById(pid);
                if (parent.StartTime.ToUniversalTime().Ticks == started)
                {
                    parent.WaitForExit();
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }
        Stop();
    }

    private static void Stop()
    {
        using Process child = Process.GetCurrentProcess();
        child.Kill();
    }

    [LibraryImport("libc", EntryPoint = "getppid")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int GetParentProcessId();
}
