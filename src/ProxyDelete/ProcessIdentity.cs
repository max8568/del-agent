using System.Runtime.InteropServices;
using System.Text;

namespace ProxyDelete;

/// A process is identified by PID plus exact start time: a PID alone can be reused.
/// Queries here work on a handle, so they all describe the same process object.
public static class ProcessIdentity
{
    public const uint QueryLimited = 0x1000;
    public const uint Terminate = 0x0001;
    public const uint DupHandle = 0x0040;
    public const uint Synchronize = 0x00100000;
    private const int ProcessProtectionLevelInfo = 7;
    private const uint PROTECTION_LEVEL_NONE = 0xFFFFFFFE;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessInformation(IntPtr h, int infoClass, out uint info, int size);

    public static DateTime? StartTime(IntPtr h)
        => GetProcessTimes(h, out long creation, out _, out _, out _) ? DateTime.FromFileTimeUtc(creation) : null;

    public static DateTime? StartTimeOf(int pid)
    {
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try { return StartTime(h); }
        finally { CloseHandle(h); }
    }

    public static string? ImagePath(IntPtr h)
    {
        var sb = new StringBuilder(32768);
        uint size = (uint)sb.Capacity;
        return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, (int)size) : null;
    }

    /// Null when Windows will not say.
    public static bool? IsProtected(IntPtr h)
        => GetProcessInformation(h, ProcessProtectionLevelInfo, out uint level, sizeof(uint)) ? level != PROTECTION_LEVEL_NONE : null;
}
