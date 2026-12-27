using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace Main.Features.Ssh;

/// <summary>Files only the user can read. ssh refuses a private key (and on Windows also a config) that others can access.</summary>
public static class SshFiles
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDir = PrivateFile | UnixFileMode.UserExecute;
    private const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                                        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>Creates the folder and corrects the access rights of everything in it.</summary>
    public static void Protect(SshHome home)
    {
        if (OperatingSystem.IsWindows())
        {
            DirectoryInfo dir = Directory.CreateDirectory(home.Dir);
            dir.SetAccessControl(UserOnly(new DirectorySecurity(), InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
        }
        else
        {
            Directory.CreateDirectory(home.Dir, PrivateDir);
            File.SetUnixFileMode(home.Dir, PrivateDir);
        }

        foreach (string file in Directory.GetFiles(home.Dir))
        {
            ProtectFile(file);
        }
    }

    public static void ProtectFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            new FileInfo(path).SetAccessControl(UserOnly(new FileSecurity(), InheritanceFlags.None));
        }
        else
        {
            File.SetUnixFileMode(path, PrivateFile);
        }
    }

    /// <summary>Private from the first byte, and complete when it has its final name.</summary>
    public static void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text), isPrivate: true);

    /// <param name="isPrivate">False: others may read it, as usual for a public key outside the app's folder.</param>
    public static void Write(string path, byte[] content, bool isPrivate)
    {
        string part = path + ".part";
        File.Delete(part);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = isPrivate ? PrivateFile : PrivateFile | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        }

        try
        {
            using (var stream = new FileStream(part, options))
            {
                stream.Write(content);
            }

            if (isPrivate)
            {
                ProtectFile(part);
            }

            File.Move(part, path, overwrite: true);
        }
        finally
        {
            File.Delete(part);
        }
    }

    /// <summary>Names of files (or the folder) that others can access. Always empty on Windows, where it is not checked.</summary>
    public static IReadOnlyList<string> FindExposed(SshHome home)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(home.Dir))
        {
            return [];
        }

        return Directory.GetFiles(home.Dir).Prepend(home.Dir).Where(IsExposed).ToList();

        static bool IsExposed(string path) => !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & Others) != 0;
    }

    /// <summary>Not inherited from the parent folder; this user, SYSTEM and administrators, which is what OpenSSH for Windows accepts.</summary>
    [SupportedOSPlatform("windows")]
    private static T UserOnly<T>(T security, InheritanceFlags inheritance) where T : FileSystemSecurity
    {
        SecurityIdentifier user = WindowsIdentity.GetCurrent().User!;
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(user);
        foreach (SecurityIdentifier who in new[]
                 {
                     user,
                     new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                 })
        {
            security.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        }

        return security;
    }
}
