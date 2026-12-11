using System.Runtime.InteropServices;
using System.Text;

namespace ProxyDelete;

public sealed record RmHit(int Pid, DateTime StartTimeUtc, string AppName, string? ServiceName, int AppType, int SessionId, string Target);

/// Asks Windows' Restart Manager which processes use a target. Unlike the handle scan
/// it also sees files loaded as a DLL or EXE, and gives friendly app and service names.
public static class RestartManagerProbe
{
    public const int MaxFilesPerFolder = 5000;
    private const int ERROR_MORE_DATA = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public uint StartLow;
        public uint StartHigh;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public int TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, StringBuilder key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint nFiles, string[] files,
        uint nApps, RM_UNIQUE_PROCESS[]? apps, uint nServices, string[]? services);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count,
        [In, Out] RM_PROCESS_INFO[]? info, ref uint rebootReasons);

    public static IReadOnlyList<RmHit> Find(IReadOnlyList<string> targets)
    {
        var hits = new List<RmHit>();
        foreach (var target in targets)
        {
            try
            {
                // A selected link stands for itself: never list what it points to.
                var attributes = File.GetAttributes(target);
                var files = attributes.HasFlag(FileAttributes.ReparsePoint) ? (attributes.HasFlag(FileAttributes.Directory) ? [] : [target])
                          : attributes.HasFlag(FileAttributes.Directory) ? ListFiles(target, MaxFilesPerFolder)
                          : [target];
                if (files.Count > 0) hits.AddRange(Query(files, target));
            }
            catch { /* a folder that vanished or a Restart Manager failure counts as "nothing found" */ }
        }
        return hits;
    }

    private static IEnumerable<RmHit> Query(IReadOnlyList<string> files, string target)
    {
        var key = new StringBuilder(33);
        if (RmStartSession(out uint session, 0, key) != 0) return [];
        try
        {
            if (RmRegisterResources(session, (uint)files.Count, files.ToArray(), 0, null, 0, null) != 0) return [];
            uint count = 0, reasons = 0;
            RM_PROCESS_INFO[]? info = null;
            int rc;
            while ((rc = RmGetList(session, out uint needed, ref count, info, ref reasons)) == ERROR_MORE_DATA)
            {
                count = needed;
                info = new RM_PROCESS_INFO[needed];
            }
            if (rc != 0 || info is null) return [];
            return info.Take((int)count).Select(i => new RmHit(
                i.Process.dwProcessId,
                DateTime.FromFileTimeUtc(((long)i.Process.StartHigh << 32) | i.Process.StartLow),
                i.strAppName,
                string.IsNullOrEmpty(i.strServiceShortName) ? null : i.strServiceShortName,
                i.ApplicationType,
                i.TSSessionId,
                target)).ToList();
        }
        finally { RmEndSession(session); }
    }

    /// Files under folder, hidden and system ones included, never following junctions
    /// or symlinks. Empty when there are more than max, so huge folders skip Restart Manager.
    public static IReadOnlyList<string> ListFiles(string folder, int max)
    {
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return [];
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };
        var files = new List<string>();
        foreach (var f in Directory.EnumerateFiles(folder, "*", options))
        {
            if (files.Count == max) return [];
            files.Add(f);
        }
        return files;
    }
}
