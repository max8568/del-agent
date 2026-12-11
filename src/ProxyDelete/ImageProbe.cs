namespace ProxyDelete;

/// Finds processes whose exe file lies inside a target.
public static class ImageProbe
{
    public static IReadOnlyList<ProbeHit> Find(IReadOnlyList<string> targets)
    {
        var normalizedTargets = targets.Select(PathMatch.Normalize).ToArray();
        var hits = new List<ProbeHit>();
        foreach (var (pid, name) in HandleProbe.ProcessNames())
        {
            if (pid == Environment.ProcessId || SensitiveProcesses.ShouldSkip(pid, name)) continue;
            var h = ProcessIdentity.OpenProcess(ProcessIdentity.QueryLimited, false, pid);
            if (h == IntPtr.Zero) continue;
            try
            {
                if (ProcessIdentity.ImagePath(h) is not { } image || ProcessIdentity.StartTime(h) is not { } start) continue;
                var normalized = PathMatch.Normalize(image);
                if (normalizedTargets.Any(t => PathMatch.IsSameOrUnder(normalized, t)))
                    hits.Add(new ProbeHit(pid, start, normalized));
            }
            finally { ProcessIdentity.CloseHandle(h); }
        }
        return hits;
    }
}
