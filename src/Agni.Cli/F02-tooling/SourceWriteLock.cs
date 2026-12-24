using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Agni.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace Agni.Cli;

[SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute",
    Justification = "The CLI does not enable unsafe code.")]
internal sealed class SourceWriteLock(
    string path, string target, FileIdentity? identity, IDisposable? lease, SafeFileHandle? source) : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    public string Target { get; } = target;

    public bool MustWriteInPlace => source is not null || FileIdentity.HasUnixMetadata(Target);

    public Task<byte[]> ReadAsync(CancellationToken cancellationToken) =>
        source is null ? File.ReadAllBytesAsync(Target, cancellationToken) : ReadLockedAsync(cancellationToken);

    private async Task<byte[]> ReadLockedAsync(CancellationToken cancellationToken)
    {
        await using FileStream input = BorrowSource(FileAccess.Read);
        return await ReadBytesAsync(input, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<byte[]> ReadBytesAsync(FileStream input, CancellationToken cancellationToken)
    {
        using var bytes = new MemoryStream();
        await input.CopyToAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes.ToArray();
    }

    public FileStream OpenForWrite() => source is null
        ? new FileStream(Target, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 4096, useAsync: true)
        : BorrowSource(FileAccess.ReadWrite);

    private FileStream BorrowSource(FileAccess access) =>
        new(new SafeFileHandle(source!.DangerousGetHandle(), ownsHandle: false), access);

    public void CheckTarget()
    {
        FilePaths.EnsureSame(path, Target);
        if (FileIdentity.Read(Target) != identity)
        {
            throw new IOException("the source was replaced while agni was running and was left as it is");
        }
    }

    public static async Task<SourceWriteLock> TakeAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            string target = FilePaths.Resolve(path);
            string folder = Path.GetDirectoryName(target)!;
            IDisposable? lease = null;
            SafeFileHandle? source = null;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    lease = await TakeWindowsAsync(folder, cancellationToken).ConfigureAwait(false);
                }
                else if (OpenUnix(folder, access: 0, out _) is { } directory)
                {
                    await LockUnixAsync(directory, cancellationToken).ConfigureAwait(false);
                    lease = directory;
                }

                FileIdentity? identity = FileIdentity.Read(target, out uint linkCount);
                if (identity is null && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
                {
                    throw new IOException("the source file could not be identified for writing");
                }

                if (!OperatingSystem.IsWindows() && (lease is null || linkCount > 1))
                {
                    source = OpenUnix(target, access: 2, out int error) ?? throw SourceOpenFailure(error);
                    await LockUnixAsync(source, cancellationToken).ConfigureAwait(false);
                }

                var held = new SourceWriteLock(path, target, identity, lease, source);
                held.CheckTarget();
                return held;
            }
            catch
            {
                source?.Dispose();
                lease?.Dispose();
                throw;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw FileWriteException.From(path, exception);
        }
    }

    private static SafeFileHandle? OpenUnix(string path, int access, out int error)
    {
        int closeOnExec = OperatingSystem.IsMacOS() ? 0x1000000 : 0x80000;
        int fd = Open(path, closeOnExec | access, 0);
        error = fd < 0 ? Marshal.GetLastPInvokeError() : 0;
        return fd < 0 ? null : new SafeFileHandle(fd, ownsHandle: true);
    }

    public static bool TryRenameUnix(string staged, string target)
    {
        if (Rename(staged, target) == 0)
        {
            return true;
        }

        int error = Marshal.GetLastPInvokeError();
        if (error is 1 or 13 or 16 or 18 or 30)
        {
            return false;
        }

        throw new IOException(new Win32Exception(error).Message);
    }

    private static Exception SourceOpenFailure(int error) => error is 1 or 13 or 30
        ? new UnauthorizedAccessException("The source file could not be opened for writing.")
        : new IOException("The source file could not be opened for locking.", new Win32Exception(error));

    private static async Task LockUnixAsync(SafeFileHandle handle, CancellationToken cancellationToken)
    {
        const int Exclusive = 2;
        const int NonBlocking = 4;
        const int Interrupted = 4;
        int wouldBlock = OperatingSystem.IsMacOS() ? 35 : 11;
        try
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Flock(handle, Exclusive | NonBlocking) == 0)
                {
                    return;
                }

                int error = Marshal.GetLastPInvokeError();
                if (error != wouldBlock && error != Interrupted)
                {
                    throw new IOException("The source could not be locked.", new Win32Exception(error));
                }

                if (elapsed.Elapsed >= Wait)
                {
                    throw new SourceBusyException();
                }

                await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static Task<IDisposable> TakeWindowsAsync(string folder, CancellationToken cancellationToken)
    {
        FileIdentity id = FileIdentity.ReadWindows(folder) ?? throw new IOException("The source folder could not be identified for locking.");
        string key = FormattableString.Invariant($"{id.Volume:X16}.{id.IndexHigh:X16}.{id.Index:X16}");
        var ready = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => HoldWindowsMutex(key, ready, cancellationToken))
        {
            IsBackground = true,
            Name = "Agni source writer",
        };
        thread.Start();
        return ready.Task;
    }

    private static void HoldWindowsMutex(string key, TaskCompletionSource<IDisposable> ready, CancellationToken cancellationToken)
    {
        try
        {
            using var mutex = new Mutex(initiallyOwned: false, @"Global\Agni.Source." + key);
            try
            {
                int signaled = WaitHandle.WaitAny([cancellationToken.WaitHandle, mutex], Wait);
                if (signaled == WaitHandle.WaitTimeout)
                {
                    throw new SourceBusyException();
                }

                if (signaled == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            catch (AbandonedMutexException)
            {
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lease = new MutexLease();
                ready.SetResult(lease);
                lease.Released.Task.GetAwaiter().GetResult();
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        catch (OperationCanceledException)
        {
            ready.TrySetCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            ready.TrySetException(exception);
        }
    }

    public void Dispose()
    {
        source?.Dispose();
        lease?.Dispose();
    }

    internal sealed class SourceBusyException() : IOException(
        "another Agni command is writing, so run the command again when it finishes");

    private sealed class MutexLease : IDisposable
    {
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => Released.TrySetResult();
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, int mode);

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    private static extern int Rename([MarshalAs(UnmanagedType.LPUTF8Str)] string source, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle handle, int operation);
}
