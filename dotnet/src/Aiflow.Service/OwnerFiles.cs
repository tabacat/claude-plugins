using System.Security.AccessControl;
using System.Security.Principal;

namespace Aiflow.Service;

/// <summary>Files that only their owner reads: the tokens of the panel and the key of the node.</summary>
public static class OwnerFiles
{
    /// <summary>
    /// Writes a new file (an old one of that name is removed first). It is empty until its rights are set: 0600 from its
    /// creation on POSIX, on Windows no inherited rights and only the current user. <paramref name="notRestricted"/>: the
    /// rights could not be set; the file is written all the same.
    /// </summary>
    public static void Write(string path, byte[] bytes, Action<Exception>? notRestricted = null)
    {
        File.Delete(path);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        new FileStream(path, options).Dispose();
        try
        {
            Restrict(path);
        }
        catch (Exception e) when (IsRefusal(e))
        {
            notRestricted?.Invoke(e);
        }

        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Only the owner reads the file from now on.</summary>
    public static void Restrict(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    /// <summary>The system did not let the rights be set.</summary>
    public static bool IsRefusal(Exception e) => e is UnauthorizedAccessException or IOException or InvalidOperationException;
}
