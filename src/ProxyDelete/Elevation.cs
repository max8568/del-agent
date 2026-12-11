using System.IO.MemoryMappedFiles;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ProxyDelete;

public static class Elevation
{
    private const int TokenElevation = 20;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint SE_PRIVILEGE_ENABLED = 0x2;
    private const int ERROR_CANCELLED = 1223;
    private static readonly UTF8Encoding Utf8 = new(false);

    // Native layout: DWORD count, then LUID_AND_ATTRIBUTES { DWORD LowPart; LONG HighPart; DWORD Attributes }.
    // A managed `long` LUID would be aligned to offset 8 instead of 4.
    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public uint LuidLow;
        public int LuidHigh;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state,
        int length, IntPtr previous, IntPtr returned);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr h, uint ms);

    public static bool IsElevated()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out var token)) return false;
        try { return GetTokenInformation(token, TokenElevation, out int elevated, sizeof(int), out _) && elevated != 0; }
        finally { CloseHandle(token); }
    }

    public static bool TryEnableDebugPrivilege() => TryEnablePrivilege("SeDebugPrivilege");

    public static bool TryEnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token)) return false;
        try
        {
            if (!LookupPrivilegeValueW(null, name, out long luid)) return false;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, LuidLow = (uint)luid, LuidHigh = (int)(luid >> 32), Attributes = SE_PRIVILEGE_ENABLED };
            // AdjustTokenPrivileges succeeds even when the privilege is missing; the last error says so.
            return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)
                   && Marshal.GetLastWin32Error() == 0;
        }
        finally { CloseHandle(token); }
    }

    public const int MaxPathsFileBytes = 1024 * 1024;

    /// Writes the paths once and hashes those same bytes, so nothing can change between
    /// writing and hashing.
    public static (string File, string Sha256) WritePathsFile(IReadOnlyList<string> paths)
    {
        var bytes = Utf8.GetBytes(string.Join("\n", paths));
        var file = Path.Combine(Path.GetTempPath(), $"ProxyDelete-{Guid.NewGuid():N}.txt");
        File.WriteAllBytes(file, bytes);
        return (file, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// Run by the elevated process. Reads the file once and checks the bytes against the
    /// hash from its command line. Never deletes the file: that path is in a folder any
    /// same-user program can write to, and the normal-rights parent cleans it up instead.
    public static IReadOnlyList<string> ReadPathsFile(string file, string expectedSha256)
    {
        byte[] bytes;
        using (var stream = File.OpenRead(file))
        {
            bytes = new byte[MaxPathsFileBytes + 1];
            int length = 0, n;
            while (length < bytes.Length && (n = stream.Read(bytes, length, bytes.Length - length)) > 0) length += n;
            if (length > MaxPathsFileBytes) throw new InvalidDataException("路徑清單太大。");
            Array.Resize(ref bytes, length);
        }
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("路徑清單在交給系統管理員權限的程式之前被改過了。");
        return Utf8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    /// ExitCode is set when the elevated run started and finished.
    /// The process named on the elevated command line is still the ProxyDelete that started
    /// us: same start time, same exe as ours, same session, and not elevated.
    public static bool IsNormalProxyDeleteParent(int pid, long startFileTimeUtc)
    {
        var h = ProcessIdentity.OpenProcess(ProcessIdentity.QueryLimited | ProcessIdentity.Synchronize, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            if (ProcessIdentity.StartTime(h)?.ToFileTimeUtc() != startFileTimeUtc) return false;
            if (WaitForSingleObject(h, 0) == 0) return false;   // exiting or exited
            if (!string.Equals(ProcessIdentity.ImagePath(h), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return false;
            using var me = Process.GetCurrentProcess();
            using var parent = Process.GetProcessById(pid);
            if (parent.SessionId != me.SessionId) return false;
            return !IsElevated(h);
        }
        catch (ArgumentException) { return false; }
        finally { ProcessIdentity.CloseHandle(h); }
    }

    private static bool IsElevated(IntPtr process)
    {
        if (!OpenProcessToken(process, TOKEN_QUERY, out var token)) return true;   // cannot tell: not trusted
        try { return !GetTokenInformation(token, TokenElevation, out int elevated, sizeof(int), out _) || elevated != 0; }
        finally { CloseHandle(token); }
    }

    /// RestoreError: restarting Explorer during the run failed (the run itself went on).
    /// PendingExplorer: an Explorer the run ended that had not exited yet when it closed.
    public sealed record ElevatedRun(bool Started, string? Error, int? ExitCode = null, string? RestoreError = null,
        (int Pid, DateTime StartTimeUtc)? PendingExplorer = null)
    {
        /// The elevated run ended programs and hands the deleting back (exit code 0).
        /// Anything else (closed without ending everything, crashed) means: do not delete.
        public bool HandedBack => Started && ExitCode == 0;
    }

    private static string PendingName(string restoreEvent) => restoreEvent + "-pending";

    /// Called by the elevated run: the desktop Explorer it ended (pid, start) has not exited
    /// yet. The parent created the 16-byte shared block and reads it at the end.
    public static void ReportPendingExplorer(string restoreEvent, int pid, DateTime startTimeUtc)
        => WithPendingBlock(restoreEvent, view =>
        {
            view.Write(8, startTimeUtc.ToFileTimeUtc());
            view.Write(0, (long)pid);
        });

    /// Clears the record, but only if it is still about this very process.
    public static void ClearPendingExplorer(string restoreEvent, int pid, DateTime startTimeUtc)
        => WithPendingBlock(restoreEvent, view =>
        {
            if (view.ReadInt64(0) == pid && view.ReadInt64(8) == startTimeUtc.ToFileTimeUtc())
                view.Write(0, 0L);
        });

    private static readonly object PendingGate = new();

    private static void WithPendingBlock(string restoreEvent, Action<MemoryMappedViewAccessor> use)
    {
        try
        {
            lock (PendingGate)
            {
                using var block = MemoryMappedFile.OpenExisting(PendingName(restoreEvent));
                using var view = block.CreateViewAccessor(0, 16);
                use(view);
            }
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException) { }
    }

    private static (int, DateTime)? ReadPendingExplorer(MemoryMappedFile block)
    {
        using var view = block.CreateViewAccessor(0, 16);
        long pid = view.ReadInt64(0), start = view.ReadInt64(8);
        return pid == 0 ? null : ((int)pid, DateTime.FromFileTimeUtc(start));
    }

    /// Starts this exe again through UAC with the paths and waits for it to finish.
    /// onStarted runs once it is running. While it runs, the elevated run can signal the
    /// named event on its command line after ending Explorer: onRestoreExplorer then runs
    /// here, with normal rights, without waiting for that window to close. The paths file is
    /// always removed afterwards. start is replaceable for tests.
    public static ElevatedRun RunElevatedAndWait(IReadOnlyList<string> paths, Action onStarted,
        Func<ProcessStartInfo, Process?>? start = null, Action? onRestoreExplorer = null)
    {
        var (file, hash) = WritePathsFile(paths);
        var eventName = $"ProxyDelete-restore-{Guid.NewGuid():N}";
        using var restore = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        using var pending = MemoryMappedFile.CreateNew(PendingName(eventName), 16);
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"--paths-file \"{file}\" --sha256 {hash} --parent {Environment.ProcessId} " +
                            $"--parent-start {ProcessIdentity.StartTimeOf(Environment.ProcessId)!.Value.ToFileTimeUtc()} " +
                            $"--restore-event {eventName}",
            };
            Process? child;
            try { child = (start ?? Process.Start)(psi); }
            catch (Win32Exception e) when (e.NativeErrorCode == ERROR_CANCELLED) { return new ElevatedRun(false, null); }
            catch (Win32Exception e) { return new ElevatedRun(false, e.Message); }
            if (child is null) return new ElevatedRun(false, "無法啟動系統管理員權限的程式。");
            using (child)
            using (var exited = new ManualResetEvent(false) { SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(child.Handle, ownsHandle: false) })
            {
                onStarted();
                string? restoreError = null;
                while (WaitHandle.WaitAny([exited, restore]) == 1)
                {
                    // A failed restore is reported, but the watch over the elevated run goes on.
                    try { onRestoreExplorer?.Invoke(); }
                    catch (Exception e) { restoreError = e.Message; }
                }
                child.WaitForExit();
                return new ElevatedRun(true, null, child.ExitCode, restoreError, ReadPendingExplorer(pending));
            }
        }
        finally { try { File.Delete(file); } catch { } }
    }

    /// Called by the elevated run right after it ended Explorer.
    public static void RequestExplorerRestore(string eventName)
    {
        if (EventWaitHandle.TryOpenExisting(eventName, out var restore))
            using (restore) restore.Set();
    }
}
