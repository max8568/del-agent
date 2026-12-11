using Microsoft.Win32;

namespace ProxyDelete;

static class Program
{
    private static readonly TimeSpan CollectQuiet = TimeSpan.FromMilliseconds(500);

    /// Exit codes: 0 everything deleted (or handed to another instance), 1 something
    /// remains or the user cancelled, 2 bad arguments.
    [STAThread]
    static int Main(string[] args)
    {
        // Explorer may start us inside the folder being deleted; don't hold it.
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        // Before any window, including the notices below.
        ApplicationConfiguration.Initialize();

        switch (args)
        {
            case ["--install"]:
                using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
                    ContextMenuRegistrar.Install(classes, Environment.ProcessPath!);
                MessageWindow.Notify("已加入右鍵選單", "可以從檔案總管的右鍵選單開啟代理刪除。", MessageSign.Done);
                return 0;

            case ["--uninstall"]:
                using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
                    ContextMenuRegistrar.Uninstall(classes);
                MessageWindow.Notify("已移除右鍵選單", "已從檔案總管的右鍵選單移除代理刪除。", MessageSign.Done);
                return 0;

            // The administrator-mode run started by the "以系統管理員身分重新檢查" button.
            case ["--paths-file", var file, "--sha256", var hash, "--parent", var parentPid, "--parent-start", var parentStart, "--restore-event", var restoreEvent]:
                bool debug = Elevation.TryEnableDebugPrivilege();
                IReadOnlyList<string> paths;
                try { paths = Elevation.ReadPathsFile(file, hash); }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    MessageWindow.Notify("發生錯誤", e.Message, MessageSign.Error);
                    return 1;
                }
                // Asked again right before Explorer would be ended: the parent must still be there.
                Func<bool> parentWaits = () => int.TryParse(parentPid, out int ppid) && long.TryParse(parentStart, out long pstart)
                                               && Elevation.IsNormalProxyDeleteParent(ppid, pstart);
                return Run(paths, parentWaits, debug ? null : "無法啟用偵錯權限，有些程式可能查不到。",
                           () => Elevation.RequestExplorerRestore(restoreEvent),
                           (pid, start) => Elevation.ReportPendingExplorer(restoreEvent, pid, start),
                           (pid, start) => Elevation.ClearPendingExplorer(restoreEvent, pid, start));

            case [var path] when !path.StartsWith("--", StringComparison.Ordinal):
                var collected = PathCollector.Collect(path, PathCollector.DefaultChannel, CollectQuiet);
                return collected is null ? 0 : Run(collected, () => false, null);

            default:
                return 2;
        }
    }

    /// Exit codes for the elevated run: 0 = every selected program was ended, the parent may
    /// delete; 3 = closed any other way, delete nothing.
    private static int Run(IReadOnlyList<string> paths, Func<bool> parentWaits, string? notice, Action? explorerEnded = null,
        Action<int, DateTime>? explorerPending = null, Action<int, DateTime>? explorerPendingDone = null)
    {
        var prompts = new DialogPrompts();
        var session = DeleteSession.ForProcess(paths, prompts, Elevation.IsElevated(), parentWaits, explorerEnded, explorerPending, explorerPendingDone);
        if (session.EndOnly && notice is null && !parentWaits())
            notice = "以系統管理員身分執行時只會結束程式，不會刪除。要刪除請從右鍵選單執行。";
        if (session.DeleteAll()) return 0;

        using var form = new LockForm(session, notice);
        prompts.Owner = form;
        Application.Run(form);
        if (session.EndOnly) return form.HandBack ? 0 : 3;
        return session.Done ? 0 : 1;
    }
}
