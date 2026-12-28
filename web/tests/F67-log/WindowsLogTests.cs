using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Live;

namespace AgniWeb.Tests.Log;

internal static class WindowsLogTests
{
    [Test]
    private static Task New_log_folders_are_private(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            Check.Skip("Windows file permissions are required.");
            return Task.CompletedTask;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using Place place = new();
        string logs = Path.Combine(place.Folder, "logs");
        string questions = Path.Combine(logs, "questions");
        string live = Path.Combine(logs, "live");
        Grant(new DirectoryInfo(place.Folder), WellKnownSidType.WorldSid, FileSystemRights.ReadData,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
        using (LogFile.Open(logs))
        {
        }

        using (LogFile.Open(questions))
        {
        }

        Check.True(new LiveFolder(logs).Write(Array.Empty<LiveTrace>()), "The live file can be written.");
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string[] trusted = [identity.User!.Value, "S-1-5-18", "S-1-5-32-544"];
        foreach (string path in new[] { logs, questions, live })
        {
            DirectorySecurity rights = new DirectoryInfo(path).GetAccessControl();
            Check.True(rights.AreAccessRulesProtected, path);
            List<string> accounts = [];
            foreach (FileSystemAccessRule rule in rights.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                accounts.Add(rule.IdentityReference.Value);
                Check.Equal(AccessControlType.Allow, rule.AccessControlType, path);
                Check.Equal(FileSystemRights.FullControl, rule.FileSystemRights, path);
            }

            Check.SameItems(trusted.Order(StringComparer.Ordinal), accounts.Order(StringComparer.Ordinal));
            Check.True(trusted.Contains(rights.GetOwner(typeof(SecurityIdentifier))?.Value), path);
        }

        using FileStream trace = LogFile.OpenRead(Path.Combine(live, "slow.json"));
        Check.True(trace.Length > 0, "The live file can be read.");
        return Task.CompletedTask;
    }

    [Test]
    private static async Task Other_accounts_are_refused_and_the_commands_repair_the_path(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            Check.Skip("Windows file permissions are required.");
            return;
        }

        using Place place = new();
        (string Name, bool Folder, bool Inherited, FileSystemRights Rights)[] cases =
        [
            ("folder read", true, false, FileSystemRights.ReadData),
            ("inherited folder write", true, true, FileSystemRights.WriteData),
            ("file delete", false, false, FileSystemRights.Delete),
            ("inherited file change permissions", false, true, FileSystemRights.ChangePermissions),
        ];
        foreach ((string name, bool folder, bool inherited, FileSystemRights rights) in cases)
        {
            string parent = Path.Combine(place.Folder, name);
            string logs = Path.Combine(parent, "logs");
            LogFile.MakeFolder(parent);
            string path = folder ? logs : Path.Combine(logs, LogFile.Name);
            if (inherited)
            {
                if (!folder)
                {
                    LogFile.MakeFolder(logs);
                }

                Grant(new DirectoryInfo(folder ? parent : logs), WellKnownSidType.WorldSid, rights,
                    folder ? InheritanceFlags.ContainerInherit : InheritanceFlags.ObjectInherit);
                if (folder)
                {
                    Directory.CreateDirectory(logs);
                }
                else
                {
                    using FileStream file = File.Create(path);
                }
            }
            else if (folder)
            {
                LogFile.MakeFolder(logs);
                Grant(new DirectoryInfo(logs), WellKnownSidType.WorldSid, rights);
            }
            else
            {
                using (LogFile.Open(logs))
                {
                }

                FileInfo entry = new(path);
                FileSecurity security = entry.GetAccessControl();
                security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), rights, AccessControlType.Allow));
                entry.SetAccessControl(security);
            }

            string problem = Refusal(path, folder);
            foreach (string command in problem.Split('\n').Skip(1))
            {
                Check.True(command.StartsWith($"icacls \"{path}\" /", StringComparison.Ordinal), name);
                using Process process = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/d /c " + command,
                    UseShellExecute = false,
                }) ?? throw new IOException("Could not start icacls.");
                await process.WaitForExitAsync(cancellationToken);
                Check.Equal(0, process.ExitCode, name);
            }

            Read(path, folder);
        }
    }

    [Test]
    private static Task Creator_owner_for_children_is_allowed(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            Check.Skip("Windows file permissions are required.");
            return Task.CompletedTask;
        }

        cancellationToken.ThrowIfCancellationRequested();
        using Place place = new();
        string logs = Path.Combine(place.Folder, "logs");
        LogFile.MakeFolder(logs);
        Grant(new DirectoryInfo(logs), WellKnownSidType.CreatorOwnerSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly);
        using LogFile file = LogFile.Open(logs);
        using FileStream reader = LogFile.OpenRead(Path.Combine(logs, LogFile.Name));
        Check.Equal(0L, reader.Length);
        return Task.CompletedTask;
    }

    private static string Refusal(string path, bool folder)
    {
        try
        {
            Read(path, folder);
        }
        catch (LogProblemException problem)
        {
            return problem.Message;
        }

        throw new CheckFailedException($"The log accepted access for other accounts at {path}.");
    }

    private static void Read(string path, bool folder)
    {
        if (folder)
        {
            LogFile.CheckReadable(path);
        }
        else
        {
            using FileStream file = LogFile.OpenRead(path);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Grant(DirectoryInfo folder, WellKnownSidType account, FileSystemRights rights,
        InheritanceFlags inheritance = InheritanceFlags.None, PropagationFlags propagation = PropagationFlags.None)
    {
        DirectorySecurity security = folder.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(account, null), rights, inheritance, propagation, AccessControlType.Allow));
        folder.SetAccessControl(security);
    }

    private sealed class Place : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("agni log rights ").FullName;

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
