using System.Runtime.InteropServices;
using ClipInstant.Application.Ports;

namespace ClipInstant.Infrastructure.Windows;

public sealed class WindowsMemorySource : ISystemMemorySource
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    public SystemMemorySnapshot? Read()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical > long.MaxValue
            || status.AvailablePhysical > long.MaxValue || status.AvailablePageFile > long.MaxValue) return null;
        return new((long)status.TotalPhysical, (long)status.AvailablePhysical, (long)status.AvailablePageFile);
    }
}
