using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Strom;

/// <summary>H1: a text file with one 256-bit key on each line, newest first, in base64.</summary>
internal static class KeyFile
{
    public static IReadOnlyList<byte[]> Read(string path)
    {
        List<byte[]> keys = [];
        foreach (var (at, line) in File.ReadAllLines(path).Index().Where(l => !string.IsNullOrWhiteSpace(l.Item)))
        {
            var key = new byte[line.Length];
            if (!Convert.TryFromBase64String(line.Trim(), key, out var length) || length != 32)
                throw new InvalidDataException($"Line {at + 1} of the key file {path} is not a 256-bit key in base64.");
            keys.Add(key[..length]);
        }
        return keys.Count > 0 ? keys : throw new InvalidDataException($"The key file {path} contains no key.");
    }

    /// <summary>Creates the file with a new key. Only the account of the operating system that creates it can read it; on Windows, so can SYSTEM and the administrators.</summary>
    /// <exception cref="IOException">The file exists.</exception>
    public static void Create(string path)
    {
        using var file = OperatingSystem.IsWindows() ? CreateOnWindows(path) : new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
        file.Write(Encoding.ASCII.GetBytes(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) + "\n"));
        file.Flush(flushToDisk: true);   // before anything is sealed with the key
    }

    [SupportedOSPlatform("windows")]
    private static FileStream CreateOnWindows(string path)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var current = WindowsIdentity.GetCurrent();
        foreach (var who in new[] { current.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
    }
}
