using System.Runtime.InteropServices;

namespace ProxyDelete.Tests;

public class PrivilegeTests
{
    // Review 09: TOKEN_PRIVILEGES must match the native layout (LUID at offset 4).
    // SeTimeZonePrivilege is in every interactive token, disabled until enabled.
    [Fact]
    public void TryEnablePrivilege_ActuallyEnablesIt()
    {
        Assert.True(Elevation.TryEnablePrivilege("SeTimeZonePrivilege"));
        Assert.True(IsEnabled("SeTimeZonePrivilege"));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PRIVILEGE_SET
    {
        public uint PrivilegeCount;
        public uint Control;
        public uint LuidLow;
        public int LuidHigh;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool PrivilegeCheck(IntPtr token, ref PRIVILEGE_SET set, out bool result);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    private static bool IsEnabled(string name)
    {
        Assert.True(OpenProcessToken(GetCurrentProcess(), 0x0008 /* TOKEN_QUERY */, out var token));
        try
        {
            Assert.True(LookupPrivilegeValueW(null, name, out long luid));
            var set = new PRIVILEGE_SET { PrivilegeCount = 1, LuidLow = (uint)luid, LuidHigh = (int)(luid >> 32) };
            Assert.True(PrivilegeCheck(token, ref set, out bool enabled));
            return enabled;
        }
        finally { CloseHandle(token); }
    }
}
