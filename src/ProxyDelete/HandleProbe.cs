using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ProxyDelete;

/// The path a process holds open, or the exe it runs from. StartTimeUtc identifies the
/// process the evidence came from, since PIDs get reused.
public sealed record ProbeHit(int Pid, DateTime StartTimeUtc, string HeldPath);

/// Walks every open handle in the system and reports the file and folder handles
/// whose path is a target or lies under one. Finds folders that are some process's
/// working directory, which Restart Manager does not report.
public static class HandleProbe
{
    private const int SystemExtendedHandleInformation = 64;
    private const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;
    private const uint DUPLICATE_SAME_ACCESS = 0x2;
    private const uint FILE_TYPE_DISK = 1;
    private const int EntrySize = 40;      // SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX on x64
    private const int HeaderSize = 16;     // NumberOfHandles + Reserved
    private static readonly TimeSpan NameTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan NameBudget = TimeSpan.FromSeconds(5);

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr srcProcess, IntPtr srcHandle, IntPtr dstProcess,
        out IntPtr dstHandle, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inherit, uint threadId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelSynchronousIo(IntPtr thread);

    private const uint THREAD_TERMINATE = 0x0001;   // the access CancelSynchronousIo needs
    private static readonly TimeSpan CancelGrace = TimeSpan.FromMilliseconds(200);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr h, StringBuilder buffer, uint length, uint flags);

    private readonly record struct Entry(int Pid, IntPtr Handle, ushort TypeIndex);

    public static IReadOnlyList<ProbeHit> Find(IReadOnlyList<string> targets) => Find(targets, out _);

    /// complete is false when some handle names could not be read in time.
    public static IReadOnlyList<ProbeHit> Find(IReadOnlyList<string> targets, out bool complete)
    {
        var normalizedTargets = targets.Select(PathMatch.Normalize).ToArray();
        int self = Environment.ProcessId;

        // Open a file of our own so the snapshot tells us which type index means "File".
        var marker = Path.GetTempFileName();
        List<Entry> entries;
        ushort fileType;
        using (var markerStream = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.DeleteOnClose))
        {
            entries = Snapshot();
            var markerHandle = markerStream.SafeFileHandle.DangerousGetHandle();
            fileType = entries.First(e => e.Pid == self && e.Handle == markerHandle).TypeIndex;
        }

        var names = ProcessNames();
        var opened = new Dictionary<int, (IntPtr Handle, DateTime Start)>();   // Handle Zero = skip
        var dups = new List<(int Pid, DateTime Start, IntPtr Dup)>();
        var me = GetCurrentProcess();
        try
        {
            foreach (var e in entries)
            {
                if (e.TypeIndex != fileType || e.Pid == self) continue;
                if (!opened.TryGetValue(e.Pid, out var proc))
                {
                    proc = (IntPtr.Zero, default);
                    if (names.TryGetValue(e.Pid, out var name)
                        && SensitiveProcesses.TryOpenSafe(e.Pid, name, out var checkedHandle, out var start))
                    {
                        // checkedHandle pins the PID to the process we checked until this open is done.
                        var h = ProcessIdentity.OpenProcess(ProcessIdentity.DupHandle | ProcessIdentity.QueryLimited, false, e.Pid);
                        CloseHandle(checkedHandle);
                        if (h != IntPtr.Zero && ProcessIdentity.StartTime(h) == start) proc = (h, start);
                        else if (h != IntPtr.Zero) CloseHandle(h);
                    }
                    opened[e.Pid] = proc;
                }
                if (proc.Handle == IntPtr.Zero) continue;
                if (!DuplicateHandle(proc.Handle, e.Handle, me, out var dup, 0, false, DUPLICATE_SAME_ACCESS)) continue;
                if (GetFileType(dup) != FILE_TYPE_DISK) { CloseHandle(dup); continue; }
                dups.Add((e.Pid, proc.Start, dup));
            }
        }
        finally
        {
            foreach (var p in opened.Values) if (p.Handle != IntPtr.Zero) CloseHandle(p.Handle);
        }

        var paths = ResolveNames(dups.Select(d => d.Dup).ToArray(), out var handedOver, out complete);
        var hits = new HashSet<ProbeHit>();
        for (int i = 0; i < dups.Count; i++)
        {
            if (!handedOver.Contains(i)) CloseHandle(dups[i].Dup);
            var path = paths[i];
            if (path is null) continue;
            string normalized;
            try { normalized = PathMatch.Normalize(path); } catch { continue; }
            if (normalizedTargets.Any(t => PathMatch.IsSameOrUnder(normalized, t)))
                hits.Add(new ProbeHit(dups[i].Pid, dups[i].Start, normalized));
        }
        return hits.ToList();
    }

    internal static Dictionary<int, string> ProcessNames()
    {
        var map = new Dictionary<int, string>();
        foreach (var p in Process.GetProcesses())
        {
            try { map[p.Id] = p.ProcessName; } catch { }
            p.Dispose();
        }
        return map;
    }

    private static List<Entry> Snapshot()
    {
        int size = 16 * 1024 * 1024;
        while (true)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                uint status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, size, out _);
                if (status == STATUS_INFO_LENGTH_MISMATCH) { size *= 2; continue; }
                if (status != 0) throw new InvalidOperationException($"NtQuerySystemInformation failed: 0x{status:X8}");

                long count = Marshal.ReadInt64(buffer);
                var list = new List<Entry>((int)count);
                for (long i = 0; i < count; i++)
                {
                    var p = buffer + HeaderSize + (nint)(i * EntrySize);
                    int pid = (int)Marshal.ReadInt64(p, 8);
                    var handle = Marshal.ReadIntPtr(p, 16);
                    ushort type = (ushort)Marshal.ReadInt16(p, 30);
                    list.Add(new Entry(pid, handle, type));
                }
                return list;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    /// Asks for each handle's path on a worker thread. A name query can block forever
    /// (synchronous handles with I/O pending). When a query makes no progress for
    /// NameTimeout the watchdog asks Windows to cancel it (CancelSynchronousIo); if it is
    /// still blocked CancelGrace later, the worker is abandoned and lookup goes on after that
    /// handle. The worker that is inside a call keeps that handle and closes it itself when
    /// the call returns, so a handle is never closed under a running call. handedOver lists
    /// those; the caller closes all the others. The whole lookup stops after NameBudget.
    private static string?[] ResolveNames(IntPtr[] handles, out HashSet<int> handedOver, out bool complete)
    {
        var results = new string?[handles.Length];
        handedOver = new HashSet<int>();
        complete = true;
        var total = Stopwatch.StartNew();
        int start = 0;
        while (start < handles.Length)
        {
            if (total.Elapsed >= NameBudget) { complete = false; break; }
            var w = new Worker { Current = start };
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                w.Thread = OpenThread(THREAD_TERMINATE, false, GetCurrentThreadId());
                ready.Set();
                RunWorker(w, handles, results);
            }) { IsBackground = true };
            thread.Start();
            ready.Wait();

            int last = start, cancelledAt = -1;
            var sinceProgress = Stopwatch.StartNew();
            bool finished;
            while (!(finished = thread.Join(50)))
            {
                int now;
                lock (w.Gate) now = w.Current;
                if (now != last) { last = now; sinceProgress.Restart(); continue; }
                if (total.Elapsed >= NameBudget) break;
                if (cancelledAt != now)
                {
                    if (sinceProgress.Elapsed < NameTimeout) continue;
                    cancelledAt = now;                 // first: ask Windows to cancel the blocked call
                    complete = false;                  // that handle's name is lost either way
                    if (w.Thread != IntPtr.Zero) CancelSynchronousIo(w.Thread);
                    sinceProgress.Restart();
                }
                else if (sinceProgress.Elapsed >= CancelGrace) break;   // still blocked after the cancel
            }
            if (w.Thread != IntPtr.Zero) CloseHandle(w.Thread);
            if (finished) break;

            int at;
            lock (w.Gate)
            {
                w.Abandoned = true;
                at = w.Current;
            }
            if (at < handles.Length) handedOver.Add(at);
            complete = false;
            start = at + 1;
        }
        return results;
    }

    private sealed class Worker
    {
        public readonly object Gate = new();
        public int Current;
        public bool Abandoned;
        public IntPtr Thread;
    }

    private static void RunWorker(Worker w, IntPtr[] handles, string?[] results)
    {
        var sb = new StringBuilder(1024);
        while (true)
        {
            int i;
            lock (w.Gate)
            {
                i = w.Current;
                if (i >= handles.Length) return;
                // Abandoned between calls: the watchdog handed handle i to us.
                if (w.Abandoned) { CloseHandle(handles[i]); return; }
            }
            var name = QueryName(handles[i], sb);
            lock (w.Gate)
            {
                // Abandoned during the call: handle i is ours to close now that the call returned.
                if (w.Abandoned) { CloseHandle(handles[i]); return; }
                results[i] = name;
                w.Current = i + 1;
            }
        }
    }

    private static string? QueryName(IntPtr handle, StringBuilder sb)
    {
        sb.Clear();
        uint len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
        if (len == 0) return null;
        if (len >= sb.Capacity)
        {
            sb.EnsureCapacity((int)len + 1);
            len = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            if (len == 0 || len >= sb.Capacity) return null;
        }
        return sb.ToString(0, (int)len);
    }
}
