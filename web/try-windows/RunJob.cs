using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public sealed class RunJob : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveLimit;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WrittenBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    private sealed class Handle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Handle() : base(true) { }
        protected override bool ReleaseHandle() { return CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Handle CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Handle OpenJobObject(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(Handle job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(Handle job, int kind, IntPtr list, int size, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(Handle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(Handle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr process, Handle job, out bool member);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private readonly Handle job;
    public readonly string Name;

    public RunJob()
    {
        Name = "Local\\AgniTry-" + Guid.NewGuid().ToString("N");
        job = CreateJobObject(IntPtr.Zero, Name);
        int error = Marshal.GetLastWin32Error();
        Limits limits = new Limits { Flags = 0x2000 };
        if (job.IsInvalid || error == 183 || !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Limits))))
        {
            if (!job.IsInvalid && error != 183)
                error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error);
        }
    }

    private RunJob(string name)
    {
        Name = name;
        job = OpenJobObject(0x0005, false, name);
        if (job.IsInvalid || !AssignProcessToJobObject(job, GetCurrentProcess()))
        {
            int error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error);
        }
    }

    public static RunJob Join(string name) { return new RunJob(name); }

    public void Stop()
    {
        if (!TerminateJobObject(job, 125))
        {
            int error = Marshal.GetLastWin32Error();
            if (Numbers().Count != 0)
                throw new Win32Exception(error);
        }
        Stopwatch time = Stopwatch.StartNew();
        while (Numbers().Count != 0)
        {
            if (time.Elapsed.TotalSeconds >= 5)
                throw new InvalidOperationException("Could not end these processes. Close them before running the checks again.\n" + Left());
            Thread.Sleep(50);
        }
    }

    public void Dispose() { job.Dispose(); }

    private List<int> Numbers()
    {
        for (int size = 256; size <= 1048576; size *= 2)
        {
            IntPtr list = Marshal.AllocHGlobal(size);
            try
            {
                if (QueryInformationJobObject(job, 3, list, size, IntPtr.Zero))
                {
                    int count = Marshal.ReadInt32(list, 4);
                    List<int> numbers = new List<int>(count);
                    for (int i = 0; i < count; i++)
                        numbers.Add(Marshal.ReadIntPtr(list, 8 + i * IntPtr.Size).ToInt32());
                    return numbers;
                }
                int error = Marshal.GetLastWin32Error();
                if (error != 234)
                    throw new Win32Exception(error);
            }
            finally
            {
                Marshal.FreeHGlobal(list);
            }
        }
        throw new InvalidOperationException("Too many processes to check. Close the programs and run the checks again.");
    }

    private sealed class Running
    {
        public int Number;
        public string Name, File, Line;

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} (PID {1}). Command: {2}",
                Show(Name), Number, Show(Line));
        }

        private static string Show(string value)
        {
            return string.IsNullOrEmpty(value) ? "unavailable" : Regex.Replace(value, @"[\p{C}\p{Zl}\p{Zp}]", " ");
        }
    }

    private Running Read(int number)
    {
        Running process = new Running { Number = number };
        try
        {
            using (Process handle = Process.GetProcessById(number))
            {
                bool member;
                if (!IsProcessInJob(handle.Handle, job, out member) || !member)
                    return process;

                string query = "SELECT Name, ExecutablePath, CommandLine FROM Win32_Process WHERE ProcessId=" +
                    number.ToString(CultureInfo.InvariantCulture);
                using (ManagementObjectSearcher search = new ManagementObjectSearcher(query))
                using (ManagementObjectCollection rows = search.Get())
                {
                    foreach (ManagementObject row in rows)
                    {
                        using (row)
                        {
                            process.Name = row["Name"] as string;
                            process.File = row["ExecutablePath"] as string;
                            process.Line = row["CommandLine"] as string;
                        }
                    }
                }
            }
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
        catch (ManagementException)
        {
        }
        catch (COMException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return process;
    }

    private List<Running> Children(int self)
    {
        List<Running> children = new List<Running>();
        foreach (int number in Numbers())
        {
            if (number != self)
                children.Add(Read(number));
        }
        List<int> still = Numbers();
        children.RemoveAll(child => !still.Contains(child.Number));
        foreach (int number in still)
        {
            if (number != self && !children.Exists(child => child.Number == number))
                children.Add(new Running { Number = number });
        }
        return children;
    }

    public string Left()
    {
        return string.Join("\n", Children(0));
    }

    public bool WaitForChildren(string dotnet, int seconds)
    {
        int self;
        using (Process process = Process.GetCurrentProcess()) { self = process.Id; }
        Stopwatch time = Stopwatch.StartNew();
        while (true)
        {
            List<int> numbers = Numbers();
            if (numbers.Count == 1 && numbers[0] == self)
                return false;
            if (!string.IsNullOrEmpty(dotnet) || time.Elapsed.TotalSeconds >= seconds)
            {
                List<Running> children = Children(self);
                if (children.Count == 0)
                    return false;
                if (!string.IsNullOrEmpty(dotnet) && children.TrueForAll(child => BuildServer(dotnet, child.File, child.Line)))
                    return true;
                if (time.Elapsed.TotalSeconds >= seconds)
                    throw new InvalidOperationException("A process stayed open after the program ended. Close it before trying again.\n" +
                        string.Join("\n", children));
            }
            Thread.Sleep(50);
        }
    }

    public static bool BuildServer(string dotnet, string file, string line)
    {
        if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(line))
            return false;

        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        if (Regex.IsMatch(file, @"\\Microsoft Visual Studio\\.+\\VC\\Tools\\MSVC\\[0-9.]+\\bin\\[a-z0-9]+\\[a-z0-9]+\\vctip\.exe\z", options))
            return true;

        string sdk = Path.Combine(Path.GetDirectoryName(dotnet), "sdk") + "\\";
        string version = @"[0-9]+\.[0-9]+\.[0-9]+(?:-[a-z0-9.-]+)?\\";
        string msbuild = Regex.Escape(sdk) + version + @"MSBuild\.dll";
        string compiler = Regex.Escape(sdk) + version + @"Roslyn\\bincore\\VBCSCompiler";
        const string node = @"\A[/-]nodemode:[0-9]+\z";
        const string pipe = @"\A[/-]pipename:\S+\z";
        string[] args = Arguments(line);
        if (args.Length < 2)
            return false;

        if (Regex.IsMatch(file, "^" + compiler + @"\.exe\z", options))
            return HasSwitch(args, 1, pipe, options);
        if (!string.Equals(file, dotnet, StringComparison.OrdinalIgnoreCase))
            return false;

        int index = string.Equals(args[1], "exec", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        if (index >= args.Length)
            return false;
        string dll = args[index];
        return (Regex.IsMatch(dll, "^" + msbuild + @"\z", options) && HasSwitch(args, index + 1, node, options)) ||
            (Regex.IsMatch(dll, "^" + compiler + @"\.dll\z", options) && HasSwitch(args, index + 1, pipe, options));
    }

    private static string[] Arguments(string line)
    {
        int count;
        IntPtr words = CommandLineToArgvW(line, out count);
        if (words == IntPtr.Zero)
            return new string[0];
        try
        {
            string[] args = new string[count];
            for (int i = 0; i < count; i++)
                args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(words, i * IntPtr.Size));
            return args;
        }
        finally
        {
            LocalFree(words);
        }
    }

    private static bool HasSwitch(string[] args, int first, string pattern, RegexOptions options)
    {
        for (int i = first; i < args.Length; i++)
        {
            if (Regex.IsMatch(args[i], pattern, options))
                return true;
        }
        return false;
    }
}
