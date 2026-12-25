using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
#if NET8_0_OR_GREATER
using System.Runtime.Versioning;
#endif

namespace FileHub.Local
{
    /// <summary>
    /// Gives a file the access control entries set on another file itself.
    /// Windows builds a file's list from those and from the entries its
    /// folder hands down; a copy gets the second kind from its own folder and
    /// none of the first. Here the first kind is carried and the second is
    /// left to the destination's folder, unless the source refuses
    /// inheritance, in which case the copy refuses it too.
    /// </summary>
#if NET8_0_OR_GREATER
    [SupportedOSPlatform("windows")]
#endif
    internal static class WindowsFileSecurity
    {
        private const int FileObject = 1; // SE_FILE_OBJECT

        private const uint DaclSecurityInformation = 0x00000004;
        private const uint ProtectedDaclSecurityInformation = 0x80000000;
        private const uint UnprotectedDaclSecurityInformation = 0x20000000;

        private const ushort DaclProtected = 0x1000; // SE_DACL_PROTECTED

        public static void CopyAccessControl(string sourcePath, string destinationPath)
        {
            var source = WindowsFileCopy.Extended(Path.GetFullPath(sourcePath));
            var destination = WindowsFileCopy.Extended(Path.GetFullPath(destinationPath));

            var error = GetNamedSecurityInfo(source, FileObject, DaclSecurityInformation,
                IntPtr.Zero, IntPtr.Zero, out var accessList, IntPtr.Zero, out var descriptor);
            if (error != 0)
                throw Failure(error, sourcePath);

            try
            {
                if (!GetSecurityDescriptorControl(descriptor, out var control, out _))
                    throw Failure((uint)Marshal.GetLastWin32Error(), sourcePath);

                // Unprotected: the system drops the inherited entries of the
                // list it is given and applies the ones of the destination's
                // own folder.
                var inheritance = (control & DaclProtected) != 0
                    ? ProtectedDaclSecurityInformation
                    : UnprotectedDaclSecurityInformation;

                error = SetNamedSecurityInfo(destination, FileObject, DaclSecurityInformation | inheritance,
                    IntPtr.Zero, IntPtr.Zero, accessList, IntPtr.Zero);
                if (error != 0)
                    throw Failure(error, destinationPath);
            }
            finally
            {
                LocalFree(descriptor);
            }
        }

        private static Exception Failure(uint error, string path)
        {
            var message = $"{new Win32Exception(unchecked((int)error)).Message} (access control list of \"{path}\")";
            return error == 5 // ERROR_ACCESS_DENIED
                ? new UnauthorizedAccessException(message)
                : (Exception)new IOException(message, unchecked((int)(0x80070000u | error)));
        }

        // These two return the error; they do not set the last error.
        [DllImport("advapi32.dll", EntryPoint = "GetNamedSecurityInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetNamedSecurityInfo(
            string objectName, int objectType, uint securityInfo,
            IntPtr owner, IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr securityDescriptor);

        [DllImport("advapi32.dll", EntryPoint = "SetNamedSecurityInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint SetNamedSecurityInfo(
            string objectName, int objectType, uint securityInfo,
            IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSecurityDescriptorControl(IntPtr securityDescriptor, out ushort control, out uint revision);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
