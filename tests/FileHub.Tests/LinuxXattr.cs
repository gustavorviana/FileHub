using System.Runtime.InteropServices;

namespace FileHub.Tests;

/// <summary>
/// Reads and writes Linux extended attributes by path, with its own calls to
/// the system: the tests check what the library wrote without going through
/// the library.
/// </summary>
internal static class LinuxXattr
{
    public const string AccessAcl = "system.posix_acl_access";

    /// <summary>A value the temp folder's file system refuses and a memory file system takes.</summary>
    public const int LargeValue = 16000;

    /// <summary>
    /// An access control list as the system stores it: owner <c>rw-</c>, user
    /// 12345 <c>r--</c>, owning group <c>---</c>, mask <c>r--</c>, others
    /// <c>---</c>. A file that gets it shows the mode <c>0640</c>: the group
    /// bits hold the mask, though the owning group itself has no access.
    /// </summary>
    public static byte[] SampleAcl { get; } = BuildSampleAcl();

    public static bool TempFolderHoldsAttributes { get; } = Holds(Path.GetTempPath(), 8, alsoAcl: true);

    /// <summary>The second volume takes a large attribute and the temp folder does not.</summary>
    public static bool TempFolderHasTheSmallerLimit { get; } =
        TempFolderHoldsAttributes && SecondVolume.Root != null
        && Holds(SecondVolume.Root, LargeValue, alsoAcl: false) && !Holds(Path.GetTempPath(), LargeValue, alsoAcl: false);

    public static void Set(string path, string name, byte[] value)
    {
        if (setxattr(path, name, value, (nuint)value.Length, 0) != 0)
            throw new IOException($"setxattr({name}) failed on \"{path}\": errno {Marshal.GetLastPInvokeError()}");
    }

    /// <summary>The value, or <c>null</c> when the file has no such attribute.</summary>
    public static byte[]? Get(string path, string name)
    {
        var size = getxattr(path, name, null, 0);
        if (size < 0)
            return null;

        var value = new byte[size];
        if (size > 0 && getxattr(path, name, value, (nuint)size) != size)
            throw new IOException($"getxattr({name}) failed on \"{path}\": errno {Marshal.GetLastPInvokeError()}");
        return value;
    }

    private static bool Holds(string folder, int valueSize, bool alsoAcl)
    {
        if (!OperatingSystem.IsLinux())
            return false;

        var probe = Path.Combine(folder, "FileHubTests_xattr_" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(probe, "probe");
            if (setxattr(probe, "user.filehub.probe", new byte[valueSize], (nuint)valueSize, 0) != 0)
                return false;
            return !alsoAcl || setxattr(probe, AccessAcl, SampleAcl, (nuint)SampleAcl.Length, 0) == 0;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is DllNotFoundException || ex is EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(probe); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static byte[] BuildSampleAcl()
    {
        const uint noId = 0xFFFFFFFF;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(2u); // version
        void Entry(ushort tag, ushort permissions, uint id) { writer.Write(tag); writer.Write(permissions); writer.Write(id); }
        Entry(0x01, 6, noId);  // owner
        Entry(0x02, 4, 12345); // a named user
        Entry(0x04, 0, noId);  // owning group
        Entry(0x10, 4, noId);  // mask
        Entry(0x20, 0, noId);  // others
        writer.Flush();
        return stream.ToArray();
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int setxattr(string path, string name, byte[] value, nuint size, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern nint getxattr(string path, string name, byte[]? value, nuint size);
}
