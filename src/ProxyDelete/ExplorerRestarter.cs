using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ProxyDelete;

public static class ExplorerRestarter
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    /// Waits up to waitForAutoRestart for the desktop shell to come back (Windows sometimes
    /// restarts it by itself); starts explorer.exe if it does not. Checks the shell's desktop
    /// window, not just "some explorer.exe": a separate folder-window process does not bring
    /// back the taskbar.
    public static void EnsureRunning(TimeSpan waitForAutoRestart)
    {
        var waited = Stopwatch.StartNew();
        while (GetShellWindow() == IntPtr.Zero)
        {
            if (waited.Elapsed >= waitForAutoRestart)
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();
                return;
            }
            Thread.Sleep(250);
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    /// The process that owns the desktop (the taskbar's Explorer), or 0 when there is none.
    public static int ShellProcessId()
    {
        var shell = GetShellWindow();
        if (shell == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(shell, out int pid);
        return pid;
    }
}
