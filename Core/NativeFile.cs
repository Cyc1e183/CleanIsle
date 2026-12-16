using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Jingyu;

// Never reopen a path for deletion after validating it. Check the final target and
// identity on the same exclusive handle that receives the disposition request.
internal static class NativeFile
{
    internal readonly record struct Stamp(uint Volume, ulong Id, long Created, long Modified, long Size);
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr sa,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int value, uint size);

    internal const FileAttributes Unsafe = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System;
    private const uint ReadAttributes = 0x80, Delete = 0x10000, OpenReparsePoint = 0x200000;

    internal static SafeFileHandle Open(string path, bool delete = false, bool directory = false, bool read = false) =>
        CreateFileW(@"\\?\" + path, ReadAttributes | (delete ? Delete : 0) | (read ? 0x80000000u : 0),
            delete ? FileShare.None : read ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, 3,
            OpenReparsePoint | (directory ? 0x2000000u : 0), IntPtr.Zero);

    internal static Stamp? Inspect(SafeFileHandle h, string path, bool directory = false, bool measure=false)
    {
        if (h.IsInvalid || !GetFileInformationByHandle(h, out var info) || (info.Attributes & Unsafe) != 0 ||
            info.Attributes.HasFlag(FileAttributes.Directory) != directory ||
            (!directory && !measure && (info.Links != 1 || info.Attributes.HasFlag(FileAttributes.ReadOnly)))) return null;
        var final = new StringBuilder(path.Length + 8);
        uint len = GetFinalPathNameByHandleW(h, final, (uint)final.Capacity, 0);
        if (len == 0 || len >= final.Capacity || !string.Equals(final.ToString(), @"\\?\" + path,
                StringComparison.OrdinalIgnoreCase)) return null;
        static long T(System.Runtime.InteropServices.ComTypes.FILETIME t) => ((long)t.dwHighDateTime << 32) | (uint)t.dwLowDateTime;
        return new Stamp(info.Volume, ((ulong)info.IdHigh << 32) | info.IdLow,
            T(info.Creation), T(info.Write), ((long)info.SizeHigh << 32) | info.SizeLow);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long AllocationSize,EndOfFile;
        public uint Links;
        public byte DeletePending,Directory;
    }
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out StandardInfo result,uint length);
    internal static (Stamp Stamp,uint Links,long Allocated)? Measurement(SafeFileHandle h,string path)
    {
        if (Inspect(h,path,measure:true) is not {} stamp || !GetFileInformationByHandleEx(h,1,out var info,(uint)Marshal.SizeOf<StandardInfo>()) || info.DeletePending!=0) return null;
        return (stamp,info.Links,info.AllocationSize);
    }
    internal static bool Erase(SafeFileHandle h)
    {
        int delete = 1;
        return SetFileInformationByHandle(h, 4, ref delete, sizeof(int));
    }
}
