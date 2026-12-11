using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ProxyDelete;

/// Refused: not attempted because the path is unsafe to hand to the shell.
public enum DeleteStatus { Deleted, Missing, Cancelled, Failed, Refused }

public sealed record DeleteResult(DeleteStatus Status, string? Error);

public static class RecycleBinDeleter
{
    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_NO_CONNECTED_ELEMENTS = 0x2000;   // page.html must not take page_files along
    private const ushort FOF_WANTNUKEWARNING = 0x4000;
    private const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
    private const int ERROR_FILE_NOT_FOUND = 2;
    private const int ERROR_PATH_NOT_FOUND = 3;
    private static readonly TimeSpan CountBudget = TimeSpan.FromMilliseconds(300);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW op);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFullPathNameW(string path, uint length, System.Text.StringBuilder buffer, IntPtr filePart);

    /// True when Win32 path handling would turn the path into a different one: trailing dots
    /// or spaces trimmed, "." or ".." resolved. Uses GetFullPathNameW itself, not
    /// Path.GetFullPath, which also expands 8.3 short names (those are fine).
    private static bool Win32Reinterprets(string path)
    {
        var sb = new System.Text.StringBuilder(32768);
        uint len = GetFullPathNameW(path, (uint)sb.Capacity, sb, IntPtr.Zero);
        return len == 0 || len >= sb.Capacity || sb.ToString(0, (int)len) != path;
    }

    private enum Presence { Present, Missing, Unknown }

    /// Present or Missing only when Windows says so; Unknown (with the error) otherwise,
    /// e.g. access denied: File.Exists would answer false for those.
    private static Presence Check(string path, out int error)
    {
        error = 0;
        if (GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES) return Presence.Present;
        error = Marshal.GetLastWin32Error();
        return error is ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND ? Presence.Missing : Presence.Unknown;
    }

    public static DeleteResult Delete(string path) => Delete(path, ShellDelete);

    /// Why the path must not be handed to the shell, or null. Win32 trims trailing dots and
    /// spaces and resolves "..": the shell would act on another item.
    internal static string? UnsafeReason(string path)
        => path.StartsWith(@"\\?\", StringComparison.Ordinal) || Win32Reinterprets(path)
            ? "Windows 會把這個名稱解讀成別的路徑（例如結尾是點或空白），沒有刪除。"
            : null;

    /// shellDelete is replaceable for tests; it returns SHFileOperation's code and abort flag.
    internal static DeleteResult Delete(string path, Func<string, (int Code, bool Aborted)> shellDelete)
    {
        if (UnsafeReason(path) is { } why) return new DeleteResult(DeleteStatus.Refused, why);

        switch (Check(path, out int error))
        {
            case Presence.Missing: return new DeleteResult(DeleteStatus.Missing, null);
            case Presence.Unknown: return new DeleteResult(DeleteStatus.Failed, Win32Message(error));
        }

        // A selected link is one item: deleting it removes the link, not what it points to.
        uint attributes = GetFileAttributesW(path);
        int? before = attributes != INVALID_FILE_ATTRIBUTES
                      && ((FileAttributes)attributes).HasFlag(FileAttributes.Directory)
                      && !((FileAttributes)attributes).HasFlag(FileAttributes.ReparsePoint)
            ? CountEntries(path) : null;
        var (code, aborted) = shellDelete(path);
        var after = Check(path, out error);

        if (code == 0 && !aborted && after == Presence.Missing)
            return new DeleteResult(DeleteStatus.Deleted, null);

        var reason = aborted && code != 0 ? "刪除被中止。" + DescribeShellError(code)
            : aborted ? "刪除被中止，沒有完成。"
            : code != 0 ? DescribeShellError(code)
            : after == Presence.Unknown ? Win32Message(error)
            : "Windows 回報成功，但項目還在。";
        if (before is not null && after != Presence.Missing)
            reason += PartialNote(before.Value, after == Presence.Present ? CountEntries(path) : -1);
        return new DeleteResult(aborted ? DeleteStatus.Cancelled : DeleteStatus.Failed, reason);
    }

    /// A hint, not a full account: counts of files and folders before and after; -1 = unknown.
    internal static string PartialNote(int before, int after)
        => before < 0 || after < 0 ? "無法確認資料夾是否已經被刪掉一部分（內容太多，來不及數完）。"
         : after < before ? $"資料夾已經被刪掉一部分：原本有 {before} 個檔案和資料夾，現在剩 {after} 個。"
         : "";

    /// Files, folders and links under the folder (a link counts as one entry and is not
    /// entered). -1 when any part cannot be listed or counting takes longer than
    /// CountBudget: it runs in the background, so one slow listing cannot hold up the delete.
    private static int CountEntries(string folder)
    {
        lock (CountGate)
        {
            // One count at a time, and at most CountTotalBudget per run: a slow or stuck folder
            // must not add up across a multi-selection or pile up background work.
            if (_lastCount is { IsCompleted: false } || CountSpent.Elapsed >= CountTotalBudget) return -1;
            var budget = Min(CountBudget, CountTotalBudget - CountSpent.Elapsed);
            CountSpent.Start();
            try
            {
                // Its own thread: a busy thread pool must not eat the time budget before counting starts.
                _lastCount = Task.Factory.StartNew(() => CountEntriesNow(folder, Stopwatch.StartNew(), budget), TaskCreationOptions.LongRunning);
                return _lastCount.Wait(budget) ? _lastCount.Result : -1;
            }
            finally { CountSpent.Stop(); }
        }
    }

    private static readonly object CountGate = new();

    /// A new delete batch (one DeleteAll) gets a fresh counting budget; the one-count-at-a-time
    /// rule still holds across batches.
    internal static void StartBatch()
    {
        lock (CountGate) CountSpent.Reset();
    }

    private static readonly TimeSpan CountTotalBudget = TimeSpan.FromSeconds(1);
    private static readonly Stopwatch CountSpent = new();
    private static Task<int>? _lastCount;
    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static int CountEntriesNow(string folder, Stopwatch clock, TimeSpan budget)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false };
        int count = 0;
        var pending = new Stack<string>();
        pending.Push(folder);
        try
        {
            while (pending.Count > 0)
            {
                foreach (var entry in new DirectoryInfo(pending.Pop()).EnumerateFileSystemInfos("*", options))
                {
                    if (clock.Elapsed > budget) return -1;
                    count++;
                    if (entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        pending.Push(entry.FullName);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return -1; }
        return count;
    }

    private static (int, bool) ShellDelete(string path)
    {
        var op = new SHFILEOPSTRUCTW
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING | FOF_NO_CONNECTED_ELEMENTS,
        };
        int code = SHFileOperationW(ref op);
        return (code, op.fAnyOperationsAborted != 0);
    }

    /// SHFileOperation returns its own DE_* codes, which overlap Win32 codes; those take
    /// precedence. Everything else is a Win32 error.
    public static string DescribeShellError(int code)
    {
        string? text = code switch
        {
            0x71 => "來源和目的地是同一個檔案。",
            0x72 => "指定了多個來源，但只有一個目的地。",
            0x73 => "來源和目的地不在同一個資料夾。",
            0x74 or 0x10074 => "不能刪除磁碟的根目錄。",
            0x75 => "操作已取消。",
            0x76 => "目的地是來源的子資料夾。",
            0x78 => "權限不足，無法刪除。",
            0x79 or 0xB7 => "路徑太長，無法刪除。",
            0x7A => "指定了多個目的地。",
            0x7C => "路徑無效。",
            0x7D => "來源和目的地在同一個上層資料夾。",
            0x7E => "目的地是檔案，不是資料夾。",
            0x80 => "目的地是資料夾，不是檔案。",
            0x81 => "名稱太長，無法刪除。",
            0x82 => "目的地是唯讀的 CD-ROM。",
            0x83 => "目的地是唯讀的 DVD。",
            0x84 => "目的地是可寫入的 CD，但無法這樣寫入。",
            0x85 => "檔案太大，目的地放不下。",
            0x86 => "來源是唯讀的 CD-ROM。",
            0x87 => "來源是唯讀的 DVD。",
            0x88 => "來源是可寫入的 CD，無法這樣刪除。",
            0x402 => "發生未知的錯誤。",
            0x10000 => "目的地發生錯誤。",
            _ => null,
        };
        return text is null ? Win32Message(code) : $"{text}（代碼 0x{code:X}）";
    }

    private static string Win32Message(int code) => $"{new Win32Exception(code).Message}（代碼 0x{code:X}）";
}
