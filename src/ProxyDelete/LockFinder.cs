using System.Runtime.InteropServices;

namespace ProxyDelete;

public static class LockFinder
{
    private const int RmService = 3;
    private const int RmCritical = 1000;

    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(int pid, out int sessionId);

    public static IReadOnlyList<LockingProcess> Find(IReadOnlyList<string> targets) => Find(targets, out _);

    /// complete is false when a lookup failed or ran out of time: the list may miss someone.
    public static IReadOnlyList<LockingProcess> Find(IReadOnlyList<string> targets, out bool complete)
    {
        // The three lookups are independent; run them together so the slowest sets the pace.
        // A lookup that fails only loses its own results.
        bool handlesComplete = false, othersComplete = true;
        var handles = Task.Run(() => OrEmpty(() => HandleProbe.Find(targets, out handlesComplete), ref othersComplete));
        var images = Task.Run(() => OrEmpty(() => ImageProbe.Find(targets), ref othersComplete));
        var rmHits = Task.Run(() => OrEmpty(() => RestartManagerProbe.Find(targets), ref othersComplete));
        var result = Assemble(handles.Result, images.Result, rmHits.Result);
        complete = handlesComplete && Volatile.Read(ref othersComplete);
        return result;
    }

    private static IReadOnlyList<T> OrEmpty<T>(Func<IReadOnlyList<T>> lookup, ref bool complete)
    {
        try { return lookup(); }
        catch (Exception) { Volatile.Write(ref complete, false); return []; }
    }

    /// Groups evidence by process identity (PID + start time). Evidence whose process is
    /// gone, or whose PID now belongs to another process, is dropped.
    public static IReadOnlyList<LockingProcess> Assemble(IEnumerable<ProbeHit> handleHits, IEnumerable<ProbeHit> imageHits, IEnumerable<RmHit> rmHits)
    {
        var held = new Dictionary<(int Pid, DateTime Start), List<string>>();
        void Add((int, DateTime) key, string path)
        {
            if (!held.TryGetValue(key, out var list)) held[key] = list = new List<string>();
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        }

        foreach (var hit in handleHits.Concat(imageHits)) Add((hit.Pid, hit.StartTimeUtc), hit.HeldPath);
        var rm = new Dictionary<(int, DateTime), RmHit>();
        foreach (var hit in rmHits)
        {
            rm.TryAdd((hit.Pid, hit.StartTimeUtc), hit);
            Add((hit.Pid, hit.StartTimeUtc), PathMatch.Normalize(hit.Target));
        }

        var names = HandleProbe.ProcessNames();
        var result = new List<LockingProcess>();
        foreach (var ((pid, start), paths) in held)
        {
            if (pid == Environment.ProcessId) continue;
            rm.TryGetValue((pid, start), out var rmHit);
            var p = Describe(pid, start, paths, rmHit, names);
            if (p is null || p.ProcessName.Equals("ProxyDelete.exe", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(p);
        }
        return result.OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Pid).ToList();
    }

    private static LockingProcess? Describe(int pid, DateTime start, List<string> paths, RmHit? rmHit, Dictionary<int, string> names)
    {
        if (!names.TryGetValue(pid, out var snapshotName)) return null;   // exited
        string? rmName = string.IsNullOrWhiteSpace(rmHit?.AppName) ? null : rmHit!.AppName;

        // Shown from what we already know; never opened (spec: stay away from these).
        if (SensitiveProcesses.ShouldSkip(pid, snapshotName))
        {
            var name = pid is 0 or 4 ? snapshotName : snapshotName + ".exe";
            var (k, r) = pid is 0 or 4 ? Classify(pid, 0, null, false) : (Killability.Critical, "Windows 必要程式，無法結束");
            return new LockingProcess(pid, start, name, rmName ?? name, null, paths, k, r);
        }

        var h = ProcessIdentity.OpenProcess(ProcessIdentity.QueryLimited, false, pid);
        if (h == IntPtr.Zero)
        {
            var name = snapshotName + ".exe";
            return new LockingProcess(pid, start, name, rmName ?? name, null, paths, Killability.Denied, "權限不足，無法確認這個程式");
        }
        try
        {
            if (ProcessIdentity.StartTime(h) != start) return null;      // the PID now belongs to another process
            var image = ProcessIdentity.ImagePath(h);
            var fileName = image is not null ? Path.GetFileName(image) : snapshotName + ".exe";
            if (!ProcessIdToSessionId(pid, out int sessionId)) sessionId = rmHit?.SessionId ?? -1;
            var (killability, reason) = Classify(pid, sessionId, rmHit?.AppType, ProcessIdentity.IsProtected(h) ?? false);
            var display = fileName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ? "檔案總管" : rmName ?? fileName;
            return new LockingProcess(pid, start, fileName, display, image, paths, killability, reason);
        }
        finally { ProcessIdentity.CloseHandle(h); }
    }

    public static (Killability Killability, string? Reason) Classify(int pid, int sessionId, int? rmAppType, bool isProtected)
    {
        if (pid is 0 or 4) return (Killability.Kernel, "系統核心，無法結束");
        if (isProtected) return (Killability.Protected, "受保護的程序，無法結束");
        if (rmAppType == RmCritical) return (Killability.Critical, "Windows 不允許結束這個程式");
        if (rmAppType == RmService || sessionId == 0) return (Killability.Service, "這是 Windows 服務，無法結束");
        return (Killability.Allowed, null);
    }
}
