namespace ProxyDelete;

public interface IPrompts
{
    bool ConfirmForceKill(LockingProcess p);
    bool ConfirmKillExplorer();
}

public enum EndPlan { GracefulThenForce, ForceOnly, NotAllowed }

/// One run of "代理刪除": the targets still to delete, why they failed, and who holds them.
public sealed class DeleteSession
{
    private static readonly TimeSpan GracefulTimeout = TimeSpan.FromSeconds(5);

    private readonly IPrompts _prompts;
    private readonly List<string> _remaining;
    private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _refused = new(StringComparer.Ordinal);
    private List<LockingProcess> _lockers = new();
    // Processes Windows refused to end, by identity; remembered until they exit.
    private readonly Dictionary<(int Pid, DateTime Start), string> _denied = new();

    public DeleteSession(IEnumerable<string> targets, IPrompts prompts)
    {
        _prompts = prompts;
        // Kept exactly as given: rewriting a path can make it name another item. Paths that
        // Windows would read as another item are set aside first, in every mode, so no lookup
        // or ending of programs ever happens on their account.
        _remaining = new List<string>();
        foreach (var path in targets.Distinct(StringComparer.Ordinal))
        {
            if (RecycleBinDeleter.UnsafeReason(path) is { } why) _refused[path] = why;
            else _remaining.Add(path);
        }
    }

    /// Any run holding admin rights only ends programs, however it was started: deleting by
    /// path with admin rights could be redirected by a normal-rights program.
    /// parentWaits says whether a normal-rights parent will restart Explorer afterwards;
    /// it is asked again right before Explorer is ended.
    public static DeleteSession ForProcess(IEnumerable<string> targets, IPrompts prompts, bool elevated, Func<bool> parentWaits,
        Action? explorerEnded = null, Action<int, DateTime>? explorerPending = null, Action<int, DateTime>? explorerPendingDone = null)
        => new(targets, prompts)
        {
            EndOnly = elevated, ParentWaits = parentWaits, ExplorerEnded = explorerEnded,
            ExplorerPending = explorerPending, ExplorerPendingDone = explorerPendingDone,
        };

    /// Elevated run: tells the parent that the desktop Explorer it ended is still exiting.
    public Action<int, DateTime>? ExplorerPending { get; init; }

    /// Elevated run: that same desktop Explorer has now exited.
    public Action<int, DateTime>? ExplorerPendingDone { get; init; }

    public IReadOnlyList<string> Remaining => _remaining;
    public IReadOnlyDictionary<string, string> Errors => _errors;
    public IReadOnlyList<LockingProcess> Lockers => _lockers;

    /// Items not attempted because their path is unsafe, with why. Kept out of Remaining:
    /// nobody gets ended on their account.
    public IReadOnlyDictionary<string, string> Refused => _refused;

    public bool Done => _remaining.Count == 0 && _refused.Count == 0;

    /// The last lookup ran out of time or failed somewhere: Lockers may miss a program.
    public bool LookupIncomplete { get; private set; }

    /// The administrator-mode run: it finds and ends programs but never deletes. Deleting by
    /// path with admin rights could be redirected by a normal-rights program; the normal
    /// window it came from deletes afterwards.
    public bool EndOnly { get; init; }

    /// For the elevated run started by "以系統管理員身分重新檢查": whether the normal-rights
    /// process that started it is still there to restart Explorer afterwards.
    public Func<bool> ParentWaits { get; init; } = () => false;

    /// Elevated run: called right after Explorer was ended, so the normal-rights parent can
    /// restart it at once instead of when this window closes.
    public Action? ExplorerEnded { get; init; }

    private void RestoreAfterExit(LockingProcess explorer, bool ownsDesktop)
    {
        if (Elevation.IsElevated())
        {
            // Only the desktop Explorer matters for the taskbar; a separate folder-window
            // Explorer must not take its place in the one record the parent reads.
            if (ownsDesktop) ExplorerPending?.Invoke(explorer.Pid, explorer.StartTimeUtc);
            // If it exits while this window is still open, tell the parent now and clear the
            // record, but only if the record is about this very process.
            var signal = ExplorerEnded;
            RestoreAfterExit(explorer.Pid, explorer.StartTimeUtc, TimeSpan.FromMinutes(2), () =>
            {
                ExplorerPendingDone?.Invoke(explorer.Pid, explorer.StartTimeUtc);
                signal?.Invoke();
            }, background: true);
        }
        else
        {
            RestoreAfterExit(explorer.Pid, explorer.StartTimeUtc, TimeSpan.FromMinutes(2),
                () => ExplorerRestarter.EnsureRunning(TimeSpan.FromSeconds(3)));
        }
    }

    /// Waits on its own thread for the process to exit, then runs restore. Errors in restore
    /// are swallowed here: there is no one to report them to on this thread, and the program
    /// must not go down because Explorer would not start. A foreground thread by default, so
    /// a closing window does not cut the restore short.
    public static Thread RestoreAfterExit(int pid, DateTime startTimeUtc, TimeSpan timeout, Action restore, bool background = false,
        Action<string>? onFailure = null)
    {
        var watch = new Thread(() =>
        {
            try
            {
                if (ProcessEnder.WaitForExit(pid, startTimeUtc, timeout)) restore();
            }
            catch (Exception e) { onFailure?.Invoke(e.Message); }
        }) { IsBackground = background, Name = "ProxyDelete Explorer watch" };
        watch.Start();
        return watch;
    }

    public static EndPlan PlanFor(LockingProcess p)
        => p.Killability != Killability.Allowed ? EndPlan.NotAllowed
         : p.ProcessName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ? EndPlan.ForceOnly
         : EndPlan.GracefulThenForce;

    /// Tries each remaining target once. True when everything is gone.
    public bool DeleteAll()
    {
        if (EndOnly) return false;
        RecycleBinDeleter.StartBatch();
        foreach (var path in _remaining.ToList())
        {
            var r = RecycleBinDeleter.Delete(path);
            switch (r.Status)
            {
                case DeleteStatus.Deleted or DeleteStatus.Missing:
                    _remaining.Remove(path);
                    _errors.Remove(path);
                    break;
                case DeleteStatus.Refused:
                    _remaining.Remove(path);
                    _errors.Remove(path);
                    _refused[path] = r.Error ?? "沒有刪除";
                    break;
                default:
                    _errors[path] = r.Error ?? "無法刪除";
                    break;
            }
        }
        return Done;
    }

    public void FindLockers()
    {
        bool complete = true;
        var found = _remaining.Count == 0 ? [] : LockFinder.Find(_remaining, out complete);
        LookupIncomplete = !complete;
        _lockers = Adjust(found, _denied, Elevation.IsElevated(), ParentWaits()).ToList();
    }

    /// Applies what this session knows on top of what LockFinder found: earlier refusals,
    /// and that Explorer may only be ended when a normal-rights process can restart it
    /// (an Explorer started with admin rights would make the taskbar admin too).
    public static IEnumerable<LockingProcess> Adjust(IEnumerable<LockingProcess> found,
        IReadOnlyDictionary<(int Pid, DateTime Start), string> denied, bool elevated, bool parentRestoresExplorer)
    {
        foreach (var p in found)
        {
            if (p.Killability == Killability.Allowed && denied.TryGetValue((p.Pid, p.StartTimeUtc), out var why))
                yield return p with { Killability = Killability.Denied, Reason = "結束時被拒絕：" + why };
            else if (p.Killability == Killability.Allowed && elevated && !parentRestoresExplorer && PlanFor(p) == EndPlan.ForceOnly)
                yield return p with { Killability = Killability.Denied, Reason = "以系統管理員身分直接執行時不能結束檔案總管，請改用右鍵選單執行" };
            else
                yield return p;
        }
    }

    /// Ends the selected processes (asking before anything forced), then deletes again.
    /// True when every selected program is gone afterwards.
    public bool EndAndRetry(IReadOnlyList<LockingProcess> selected)
    {
        int notEnded = 0;
        void Kill(LockingProcess p)
        {
            var error = ProcessEnder.ForceKill(p.Pid, p.StartTimeUtc);
            if (error is not null) { _denied[(p.Pid, p.StartTimeUtc)] = error; notEnded++; }
        }
        notEnded += selected.Count(p => PlanFor(p) == EndPlan.NotAllowed);

        bool explorerKilled = false;
        try
        {
            // Ask every program to close at the same time, so the wait is 5 seconds in total.
            var graceful = selected.Where(p => PlanFor(p) == EndPlan.GracefulThenForce)
                .Select(p => (Process: p, Outcome: Task.Factory.StartNew(
                    () => ProcessEnder.TryCloseGracefully(p.Pid, p.StartTimeUtc, GracefulTimeout),
                    TaskCreationOptions.LongRunning)))
                .ToList();
            Task.WaitAll(graceful.Select(g => (Task)g.Outcome).ToArray());
            foreach (var (p, outcome) in graceful)
            {
                switch (outcome.Result)
                {
                    case CloseOutcome.AccessDenied:
                        _denied[(p.Pid, p.StartTimeUtc)] = "權限不足，無法結束這個程式";
                        notEnded++;
                        break;
                    case CloseOutcome.NotAsked:       // the close request did not get through; try again later
                        notEnded++;
                        break;
                    case CloseOutcome.StillRunning or CloseOutcome.NoWindows:
                        if (_prompts.ConfirmForceKill(p)) Kill(p);
                        else notEnded++;
                        break;
                }
            }

            var explorers = selected.Where(p => PlanFor(p) == EndPlan.ForceOnly).ToList();
            if (explorers.Count > 0)
            {
                if (_prompts.ConfirmKillExplorer())
                {
                    foreach (var p in explorers)
                    {
                        // Elevated: the normal-rights parent must still be there to restart Explorer.
                        // Checked after the question, right before ending it: the user may take a while.
                        if (Elevation.IsElevated() && !ParentWaits())
                        {
                            _denied[(p.Pid, p.StartTimeUtc)] = "啟動這個視窗的一般權限程式已經不在，沒有人能重新開啟檔案總管";
                            notEnded++;
                            continue;
                        }
                        // Which Explorer owns the desktop is checked before the end request:
                        // afterwards its desktop window may already be gone.
                        bool ownsDesktop = p.Pid == ExplorerRestarter.ShellProcessId();
                        var error = ProcessEnder.ForceKill(p.Pid, p.StartTimeUtc, out bool accepted);
                        if (error is null)
                        {
                            explorerKilled = true;
                            if (Elevation.IsElevated()) ExplorerEnded?.Invoke();
                        }
                        else
                        {
                            _denied[(p.Pid, p.StartTimeUtc)] = error;
                            notEnded++;
                            // Accepted but still exiting (pending I/O): restore once it is really gone.
                            if (accepted) RestoreAfterExit(p, ownsDesktop);
                        }
                    }
                }
                else notEnded += explorers.Count;
            }

            if (EndOnly || !DeleteAll()) FindLockers();
            else _lockers = new();
            return notEnded == 0;
        }
        finally
        {
            // Whatever failed above, the taskbar comes back.
            if (explorerKilled && !Elevation.IsElevated())
                ExplorerRestarter.EnsureRunning(TimeSpan.FromSeconds(3));
        }
    }
}
