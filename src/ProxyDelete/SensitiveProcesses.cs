namespace ProxyDelete;

/// Processes the handle scan must never open for handle duplication: Windows core
/// processes and the security software. Touching these looks like credential theft
/// to Defender for Endpoint, and they practically never hold a user's files.
public static class SensitiveProcesses
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "smss", "csrss", "wininit", "winlogon",
        "lsass", "LsaIso", "services",
        "MsMpEng", "NisSrv", "MpDefenderCoreService", "MsSense",
    };

    public static bool ShouldSkip(int pid, string processName)
        => pid is 0 or 4
           || Names.Contains(processName)
           || processName.StartsWith("Sense", StringComparison.OrdinalIgnoreCase);

    /// True only when, with limited query rights alone, we could confirm that the process
    /// is the one the snapshot named, that it is not sensitive and not protected. Anything
    /// we cannot confirm counts as unsafe. On success checkedHandle stays open: while it
    /// is, Windows cannot give the PID to another process, so a later open by PID reaches
    /// this same process. The caller closes it.
    public static bool TryOpenSafe(int pid, string snapshotName, out IntPtr checkedHandle, out DateTime startTimeUtc)
    {
        checkedHandle = IntPtr.Zero;
        startTimeUtc = default;
        if (ShouldSkip(pid, snapshotName)) return false;
        var h = ProcessIdentity.OpenProcess(ProcessIdentity.QueryLimited, false, pid);
        if (h == IntPtr.Zero) return false;
        bool safe = false;
        try
        {
            if (ProcessIdentity.StartTime(h) is not { } start) return false;
            if (ProcessIdentity.ImagePath(h) is not { } image) return false;
            var exeName = Path.GetFileNameWithoutExtension(image);
            if (!exeName.Equals(snapshotName, StringComparison.OrdinalIgnoreCase) || ShouldSkip(pid, exeName)) return false;
            if (ProcessIdentity.IsProtected(h) is not false) return false;
            startTimeUtc = start;
            checkedHandle = h;
            safe = true;
            return true;
        }
        finally { if (!safe) ProcessIdentity.CloseHandle(h); }
    }
}
