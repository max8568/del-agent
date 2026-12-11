using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ProxyDelete;

/// Replaced: the PID now belongs to a different process (its start time differs).
/// NotAsked: a window is still there but the close request could not be posted (e.g. its
/// message queue is full); the program has had no chance to save.
public enum CloseOutcome { Exited, StillRunning, NoWindows, AlreadyGone, Replaced, AccessDenied, NotAsked }

/// Works on one process handle from check to action: while we hold it, Windows will not
/// give the PID to another process, so what we checked is what we act on.
public static class ProcessEnder
{
    private const uint WM_CLOSE = 0x0010;
    private const int ERROR_ACCESS_DENIED = 5;
    private const uint WAIT_OBJECT_0 = 0;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr h, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr h, uint ms);

    /// Asks every visible top-level window of the process to close, like clicking X,
    /// then waits up to timeout for the process to exit.
    public static CloseOutcome TryCloseGracefully(int pid, DateTime startTimeUtc, TimeSpan timeout)
    {
        var h = OpenSame(pid, startTimeUtc, 0, out var outcome);
        if (h == IntPtr.Zero) return outcome;
        try
        {
            var windows = new List<IntPtr>();
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out int owner);
                if (owner == pid && IsWindowVisible(hwnd)) windows.Add(hwnd);
                return true;
            }, IntPtr.Zero);
            if (windows.Count == 0) return CloseOutcome.NoWindows;

            int delivered = 0;
            bool refused = false, notAsked = false;
            foreach (var hwnd in windows)
            {
                // A window handle can be destroyed and reused; check the owner right before sending.
                GetWindowThreadProcessId(hwnd, out int owner);
                if (owner != pid) continue;
                if (PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero)) delivered++;
                else if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) refused = true;   // e.g. blocked by UIPI
                else if (IsWindow(hwnd)) notAsked = true;                                     // e.g. queue full
                // otherwise the window is gone
            }
            // A window that could not be asked has not had the chance to save: do not offer
            // forcing it as if it had ignored us.
            if (refused) return CloseOutcome.AccessDenied;
            if (notAsked) return CloseOutcome.NotAsked;
            if (delivered == 0) return CloseOutcome.NoWindows;
            return WaitForSingleObject(h, (uint)timeout.TotalMilliseconds) == WAIT_OBJECT_0
                ? CloseOutcome.Exited : CloseOutcome.StillRunning;
        }
        finally { ProcessIdentity.CloseHandle(h); }
    }

    /// Null when the process ended, was already gone, or the PID now belongs to another
    /// process (left alone); otherwise why it could not be ended.
    public static string? ForceKill(int pid, DateTime startTimeUtc) => ForceKill(pid, startTimeUtc, out _);

    /// accepted: Windows took the end request. The process may still need a while to exit
    /// (pending I/O must finish or be cancelled first); then the result is a message.
    public static string? ForceKill(int pid, DateTime startTimeUtc, out bool accepted)
    {
        accepted = false;
        var h = OpenSame(pid, startTimeUtc, ProcessIdentity.Terminate, out var outcome);
        if (h == IntPtr.Zero)
        {
            accepted = outcome != CloseOutcome.AccessDenied;
            return outcome == CloseOutcome.AccessDenied ? "權限不足，無法結束這個程式" : null;
        }
        try
        {
            if (!TerminateProcess(h, 1)) return new Win32Exception(Marshal.GetLastWin32Error()).Message;
            accepted = true;
            return WaitForSingleObject(h, 3000) == WAIT_OBJECT_0 ? null : "程式沒有在 3 秒內結束";
        }
        finally { ProcessIdentity.CloseHandle(h); }
    }

    /// Waits up to timeout for the process to exit; true when it did (or is already gone).
    public static bool WaitForExit(int pid, DateTime startTimeUtc, TimeSpan timeout)
    {
        var h = OpenSame(pid, startTimeUtc, 0, out _);
        if (h == IntPtr.Zero) return true;
        try { return WaitForSingleObject(h, (uint)timeout.TotalMilliseconds) == WAIT_OBJECT_0; }
        finally { ProcessIdentity.CloseHandle(h); }
    }

    /// A handle to the process if it is still the one we found and still running;
    /// otherwise Zero, with why in failure.
    private static IntPtr OpenSame(int pid, DateTime startTimeUtc, uint access, out CloseOutcome failure)
    {
        var h = ProcessIdentity.OpenProcess(access | ProcessIdentity.QueryLimited | ProcessIdentity.Synchronize, false, pid);
        if (h == IntPtr.Zero)
        {
            failure = Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED ? CloseOutcome.AccessDenied : CloseOutcome.AlreadyGone;
            return IntPtr.Zero;
        }
        if (ProcessIdentity.StartTime(h) != startTimeUtc) failure = CloseOutcome.Replaced;
        else if (WaitForSingleObject(h, 0) == WAIT_OBJECT_0) failure = CloseOutcome.AlreadyGone;
        else { failure = default; return h; }
        ProcessIdentity.CloseHandle(h);
        return IntPtr.Zero;
    }
}
