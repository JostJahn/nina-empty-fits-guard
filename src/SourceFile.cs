using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NinaEmptyFits;

/// <summary>Deletes by verified Windows file handle instead of by a reusable name.</summary>
internal static class SourceFile {
    [StructLayout(LayoutKind.Sequential)]
    internal struct Identity {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Access;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Write;
        internal uint Volume;
        internal uint SizeHigh;
        internal uint SizeLow;
        internal uint Links;
        internal uint IndexHigh;
        internal uint IndexLow;

        internal bool Matches(Identity other) =>
            Volume == other.Volume && IndexHigh == other.IndexHigh && IndexLow == other.IndexLow &&
            SizeHigh == other.SizeHigh && SizeLow == other.SizeLow &&
            Creation.Equals(other.Creation) && Write.Equals(other.Write);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern SafeFileHandle Open(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Identity identity);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file,
        int informationClass, ref byte delete, uint size);

    internal static Identity ReadIdentity(SafeFileHandle file) {
        if (!GetFileInformationByHandle(file, out Identity identity)) {
            throw new IOException("The source file identity could not be read.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
        if (identity.IndexHigh == 0 && identity.IndexLow == 0) {
            throw new IOException("The source drive does not provide a unique file ID.");
        }
        return identity;
    }

    internal static bool DeleteIfUnchanged(string path, Identity expected, Func<bool>? stillCurrent = null) {
        const uint delete = 0x00010000;
        const uint readAttributes = 0x80;
        const int fileDispositionInfo = 4;
        using SafeFileHandle handle = Open(path, delete | readAttributes, FileShare.Read,
            IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
        if (handle.IsInvalid) {
            throw new IOException("The source file could not be opened for deletion.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
        if (!expected.Matches(ReadIdentity(handle))) {
            throw new IOException("The source file was replaced or modified after analysis.");
        }
        // Opening and checking a network file may take time. Commit only
        // if the worker still has permission for this exact configuration.
        if (stillCurrent is not null && !stillCurrent()) return false;
        byte deleteOnClose = 1;
        if (!SetFileInformationByHandle(handle, fileDispositionInfo, ref deleteOnClose, sizeof(byte))) {
            throw new IOException("The source file could not be deleted.",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
        return true;
    }
}
