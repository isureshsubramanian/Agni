using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AgniWatch;

[SupportedOSPlatform("windows")]
internal static class WindowsLogRights
{
    private const FileSystemRights DataRights = FileSystemRights.FullControl & ~FileSystemRights.Synchronize;
    private const int GenericRights = unchecked((int)0xF0000000);
    private const InheritanceFlags Children = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
    private const AccessControlSections OwnerAndAccess = AccessControlSections.Owner | AccessControlSections.Access;
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Creator = new(WellKnownSidType.CreatorOwnerSid, null);

    internal static void CreateFolder(string path)
    {
        DirectoryInfo folder = new(path);
        if (!folder.Exists)
        {
            DirectorySecurity security = new();
            Protect(security, Children);
            folder.Create(security);
        }
    }

    internal static FileStream CreateFile(string path, FileStreamOptions options)
    {
        FileSecurity security = new();
        Protect(security, InheritanceFlags.None);
        FileSystemRights rights = FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize;
        if (options.Access == FileAccess.ReadWrite)
        {
            rights |= FileSystemRights.Read;
        }

        return new FileInfo(path).Create(options.Mode, rights, options.Share, options.BufferSize, options.Options, security);
    }

    internal static void CheckFolder(DirectoryInfo folder) =>
        Check(folder.GetAccessControl(OwnerAndAccess), folder.FullName, isFolder: true);

    internal static void CheckFile(FileInfo file) =>
        Check(file.GetAccessControl(OwnerAndAccess), file.FullName, isFolder: false);

    internal static void CheckFile(FileStream file, string path) =>
        Check(file.GetAccessControl(), path, isFolder: false);

    private static SecurityIdentifier CurrentUser()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new IOException("The user of this program is not known.");
    }

    private static void Protect(FileSystemSecurity security, InheritanceFlags inheritance)
    {
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (SecurityIdentifier account in new[] { CurrentUser(), System, Administrators })
        {
            security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        }
    }

    private static bool Trusted(SecurityIdentifier? account, SecurityIdentifier user) =>
        account == user || account == System || account == Administrators;

    private static void Check(FileSystemSecurity security, string path, bool isFolder)
    {
        SecurityIdentifier user = CurrentUser();
        RawSecurityDescriptor descriptor = new(security.GetSecurityDescriptorBinaryForm(), 0);
        bool trustedOwner = Trusted(descriptor.Owner, user);
        if (!trustedOwner || descriptor.DiscretionaryAcl is not { } rules)
        {
            throw Refusal(path, isFolder, user, trustedOwner);
        }

        foreach (GenericAce rule in rules)
        {
            if (rule is KnownAce allow
                && (rule is QualifiedAce { AceQualifier: AceQualifier.AccessAllowed } || rule is CompoundAce)
                && !Trusted(allow.SecurityIdentifier, user)
                && (allow.AccessMask & ((int)DataRights | GenericRights)) != 0
                && !(allow.SecurityIdentifier == Creator && (allow.AceFlags & AceFlags.InheritOnly) != 0))
            {
                throw Refusal(path, isFolder, user, trustedOwner);
            }
        }
    }

    private static LogProblemException Refusal(string path, bool isFolder, SecurityIdentifier user, bool trustedOwner)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string target = $"\"{(Path.EndsInDirectorySeparator(path) ? path + "." : path)}\"";
        string rights = isFolder ? "(OI)(CI)F" : "F";
        string owner = trustedOwner ? "" : $"icacls {target} /setowner \"*{user.Value}\"\n";
        string kind = isFolder ? "folder" : "file";
        return new LogProblemException(
            $"Fix the Windows permissions on the security log {kind} with these commands.\n" +
            owner +
            $"icacls {target} /reset\n" +
            $"icacls {target} /grant:r \"*{user.Value}:{rights}\" \"*{System.Value}:{rights}\" \"*{Administrators.Value}:{rights}\"\n" +
            $"icacls {target} /inheritance:r");
    }
}
