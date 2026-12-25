#if NET8_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileHub.Local
{
    /// <summary>
    /// What Linux keeps for a file beside the content and the permission
    /// bits, as extended attributes: the POSIX access control list
    /// (<c>system.posix_acl_access</c>) and the attributes applications set
    /// (<c>user.*</c>). Neither <c>File.Copy</c> nor a stream copy carries
    /// them. Works on open files, so a copy can set them before its first byte.
    /// <para>
    /// The <c>security.*</c> and <c>trusted.*</c> attributes belong to the
    /// system (SELinux labels, capabilities) and are left to it.
    /// </para>
    /// </summary>
    [SupportedOSPlatform("linux")]
    internal static class LinuxFileMetadata
    {
        private static readonly byte[] AccessAclName = Encoding.ASCII.GetBytes("system.posix_acl_access\0");
        private static readonly byte[] UserPrefix = Encoding.ASCII.GetBytes("user.");

        private const int NoData = 61;        // ENODATA: the file has no such attribute
        private const int NotSupported = 95;  // ENOTSUP: the file system keeps none
        private const int OutOfRange = 34;    // ERANGE: the value grew between two calls

        // posix_acl_xattr.h
        private const int AclVersion = 2;
        private const int AclHeaderSize = 4;
        private const int AclEntrySize = 8;
        private const int AclGroupObject = 0x04;
        private const int AclMask = 0x10;

        private const int Attempts = 4;

        /// <summary>The access control list as the system stores it, or <c>null</c> when the file has none.</summary>
        public static byte[] ReadAccessAcl(SafeFileHandle file) => Read(file, AccessAclName);

        /// <summary>Gives <paramref name="file"/> the list read by <see cref="ReadAccessAcl"/>.</summary>
        public static void WriteAccessAcl(SafeFileHandle file, byte[] acl) => Write(file, AccessAclName, acl);

        /// <summary>Leaves <paramref name="file"/> with its permission bits only.</summary>
        public static void RemoveAccessAcl(SafeFileHandle file)
        {
            using (var descriptor = new Descriptor(file))
            {
                if (fremovexattr(descriptor.Value, AccessAclName) == 0)
                    return;

                var error = Marshal.GetLastWin32Error();
                if (error != NoData && error != NotSupported)
                    throw Failure(error, AccessAclName);
            }
        }

        /// <summary>
        /// The permission bits a copy without the list may have. With a list,
        /// the group bits of the mode hold its mask, the most any named user
        /// or group can get, not what the owning group gets. Without the list
        /// those bits would hand the mask to the owning group, so they are
        /// cut down to that group's own entry. A list that cannot be read
        /// gives the group nothing.
        /// </summary>
        public static UnixFileMode WithoutAccessAcl(UnixFileMode bits, byte[] acl)
        {
            const UnixFileMode groupBits = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;

            var owningGroup = TryReadOwningGroup(acl, out var permissions) ? permissions : 0;
            var allowed = (UnixFileMode)((owningGroup & 7) << 3);
            return (bits & ~groupBits) | (bits & allowed);
        }

        private static bool TryReadOwningGroup(byte[] acl, out int permissions)
        {
            permissions = 0;
            if (acl.Length < AclHeaderSize || (acl.Length - AclHeaderSize) % AclEntrySize != 0
                || (acl[0] | (acl[1] << 8) | (acl[2] << 16) | (acl[3] << 24)) != AclVersion) // little-endian on every machine
                return false;

            int? group = null;
            var mask = 7;
            for (var offset = AclHeaderSize; offset < acl.Length; offset += AclEntrySize)
            {
                var tag = acl[offset] | (acl[offset + 1] << 8);
                var entry = acl[offset + 2] | (acl[offset + 3] << 8);
                if (tag == AclGroupObject) group = entry;
                else if (tag == AclMask) mask = entry;
            }

            if (group == null)
                return false;

            permissions = group.Value & mask;
            return true;
        }

        /// <summary>
        /// Gives <paramref name="destination"/> every <c>user.*</c> attribute
        /// of <paramref name="source"/>. Returns how many there were.
        /// </summary>
        public static int CopyUserAttributes(SafeFileHandle source, SafeFileHandle destination)
        {
            var copied = 0;
            foreach (var name in ListUserAttributes(source))
            {
                var value = Read(source, name);
                if (value == null)
                    continue; // removed since the listing

                Write(destination, name, value);
                copied++;
            }

            return copied;
        }

        // Names stay as the bytes the system gave: they need not be text.
        private static List<byte[]> ListUserAttributes(SafeFileHandle file)
        {
            var names = new List<byte[]>();
            using (var descriptor = new Descriptor(file))
            {
                byte[] list = null;
                var length = 0;
                for (var attempt = 0; ; attempt++)
                {
                    var size = (long)flistxattr(descriptor.Value, null, UIntPtr.Zero);
                    if (size < 0)
                    {
                        var error = Marshal.GetLastWin32Error();
                        if (error == NotSupported)
                            return names;
                        throw Failure(error, null);
                    }

                    if (size == 0)
                        return names;

                    list = new byte[size];
                    var read = (long)flistxattr(descriptor.Value, list, (UIntPtr)(ulong)list.Length);
                    if (read >= 0)
                    {
                        length = (int)read;
                        break;
                    }

                    var readError = Marshal.GetLastWin32Error();
                    if (readError != OutOfRange || attempt + 1 == Attempts)
                        throw Failure(readError, null);
                }

                for (var start = 0; start < length;)
                {
                    var end = Array.IndexOf(list, (byte)0, start, length - start);
                    if (end < 0) end = length;

                    if (end - start > UserPrefix.Length && StartsWith(list, start, UserPrefix))
                    {
                        var name = new byte[end - start + 1]; // keeps the terminator
                        Array.Copy(list, start, name, 0, end - start);
                        names.Add(name);
                    }

                    start = end + 1;
                }
            }

            return names;
        }

        private static bool StartsWith(byte[] buffer, int start, byte[] prefix)
        {
            for (var i = 0; i < prefix.Length; i++)
                if (buffer[start + i] != prefix[i])
                    return false;
            return true;
        }

        private static byte[] Read(SafeFileHandle file, byte[] name)
        {
            using (var descriptor = new Descriptor(file))
            {
                for (var attempt = 0; ; attempt++)
                {
                    var size = (long)fgetxattr(descriptor.Value, name, null, UIntPtr.Zero);
                    if (size < 0)
                    {
                        var error = Marshal.GetLastWin32Error();
                        if (error == NoData || error == NotSupported)
                            return null;
                        throw Failure(error, name);
                    }

                    var value = new byte[size];
                    if (size == 0)
                        return value;

                    var read = (long)fgetxattr(descriptor.Value, name, value, (UIntPtr)(ulong)value.Length);
                    if (read >= 0)
                    {
                        if (read != value.Length)
                            Array.Resize(ref value, (int)read);
                        return value;
                    }

                    var readError = Marshal.GetLastWin32Error();
                    if (readError == NoData)
                        return null;
                    if (readError != OutOfRange || attempt + 1 == Attempts)
                        throw Failure(readError, name);
                }
            }
        }

        private static void Write(SafeFileHandle file, byte[] name, byte[] value)
        {
            using (var descriptor = new Descriptor(file))
            {
                if (fsetxattr(descriptor.Value, name, value, (UIntPtr)(ulong)value.Length, 0) != 0)
                    throw Failure(Marshal.GetLastWin32Error(), name);
            }
        }

        private static IOException Failure(int error, byte[] name)
        {
            var message = new Win32Exception(error).Message;
            return name == null
                ? new IOException($"{message} (extended attributes)")
                : new IOException($"{message} (extended attribute \"{Encoding.UTF8.GetString(name, 0, name.Length - 1)}\")");
        }

        // Keeps the handle open for as long as its descriptor is in use.
        private readonly struct Descriptor : IDisposable
        {
            private readonly SafeFileHandle _handle;
            private readonly bool _held;

            public Descriptor(SafeFileHandle handle)
            {
                _handle = handle;
                _held = false;
                handle.DangerousAddRef(ref _held);
                Value = handle.DangerousGetHandle().ToInt32();
            }

            public int Value { get; }

            public void Dispose()
            {
                if (_held) _handle.DangerousRelease();
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern IntPtr flistxattr(int descriptor, byte[] list, UIntPtr size);

        [DllImport("libc", SetLastError = true)]
        private static extern IntPtr fgetxattr(int descriptor, byte[] name, byte[] value, UIntPtr size);

        [DllImport("libc", SetLastError = true)]
        private static extern int fsetxattr(int descriptor, byte[] name, byte[] value, UIntPtr size, int flags);

        [DllImport("libc", SetLastError = true)]
        private static extern int fremovexattr(int descriptor, byte[] name);
    }
}
#endif
