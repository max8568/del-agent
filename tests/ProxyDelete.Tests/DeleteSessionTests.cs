namespace ProxyDelete.Tests;

public sealed class DeleteSessionTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    private sealed class FakePrompts : IPrompts
    {
        public bool ForceAnswer { get; init; }
        public bool ExplorerAnswer { get; init; }
        public List<LockingProcess> ForceAsked { get; } = new();
        public int ExplorerAsked { get; private set; }
        public bool ConfirmForceKill(LockingProcess p) { ForceAsked.Add(p); return ForceAnswer; }
        public bool ConfirmKillExplorer() { ExplorerAsked++; return ExplorerAnswer; }
    }

    private static LockingProcess Fake(string processName, Killability k)
        => new(1234, DateTime.UtcNow, processName, processName, null, [@"C:\x"], k, null);

    private static DeleteSession Locked(string path, FakePrompts prompts)
    {
        var s = new DeleteSession([path], prompts);
        Assert.False(s.DeleteAll());
        s.FindLockers();
        return s;
    }

    [Fact]
    public void DeleteAll_Unlocked_Completes()
    {
        var s = new DeleteSession([tmp.File("a.txt"), tmp.File("b.txt")], new FakePrompts());
        Assert.True(s.DeleteAll());
        Assert.Empty(s.Remaining);
    }

    [Fact]
    public void DeleteAll_Missing_CountsAsDone()
        => Assert.True(new DeleteSession([Path.Combine(tmp.Path, "gone")], new FakePrompts()).DeleteAll());

    [Fact]
    public void Locked_StaysRemaining_AndLockerFound()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var s = new DeleteSession([f, tmp.File("ok.txt")], new FakePrompts());
        Assert.False(s.DeleteAll());
        Assert.Single(s.Remaining);
        Assert.True(s.Errors.ContainsKey(s.Remaining[0]));
        s.FindLockers();
        Assert.Contains(s.Lockers, x => x.Pid == h.Pid);
    }

    [Fact]
    public void EndAndRetry_NoWindow_AsksForce_ThenDeletes()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var prompts = new FakePrompts { ForceAnswer = true };
        var s = Locked(f, prompts);
        s.EndAndRetry(s.Lockers.Where(x => x.Pid == h.Pid).ToList());
        Assert.Single(prompts.ForceAsked);
        Assert.Empty(s.Remaining);
        Assert.False(File.Exists(f));
    }

    [Fact]
    public void EndAndRetry_WindowThatCloses_DoesNotAskForce()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("window", f);
        var prompts = new FakePrompts();
        var s = Locked(f, prompts);
        s.EndAndRetry(s.Lockers.Where(x => x.Pid == h.Pid).ToList());
        Assert.Empty(prompts.ForceAsked);
        Assert.Empty(s.Remaining);
    }

    [Fact]
    public void EndAndRetry_ForceDeclined_KeepsProcess_AndRefreshesLockers()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var s = Locked(f, new FakePrompts { ForceAnswer = false });
        s.EndAndRetry(s.Lockers.Where(x => x.Pid == h.Pid).ToList());
        Assert.False(h.HasExited);
        Assert.Single(s.Remaining);
        Assert.Contains(s.Lockers, x => x.Pid == h.Pid);
    }

    [Fact] public void PlanFor_Explorer_IsForceOnly() => Assert.Equal(EndPlan.ForceOnly, DeleteSession.PlanFor(Fake("explorer.exe", Killability.Allowed)));
    [Fact] public void PlanFor_ExplorerAnyCase_IsForceOnly() => Assert.Equal(EndPlan.ForceOnly, DeleteSession.PlanFor(Fake("Explorer.EXE", Killability.Allowed)));
    [Fact] public void PlanFor_Service_IsNotAllowed() => Assert.Equal(EndPlan.NotAllowed, DeleteSession.PlanFor(Fake("svc.exe", Killability.Service)));
    [Fact] public void PlanFor_Normal_IsGraceful() => Assert.Equal(EndPlan.GracefulThenForce, DeleteSession.PlanFor(Fake("EXCEL.EXE", Killability.Allowed)));
}

public sealed class DeleteSessionDeniedTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    private sealed class YesPrompts : IPrompts
    {
        public bool ConfirmForceKill(LockingProcess p) => true;
        public bool ConfirmKillExplorer() => true;
    }

    // Review 14: a refused kill leaves the process alive and not offered again.
    [Fact]
    public void RefusedKill_ProcessSurvives_AndIsNotOfferedAgain()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f, "--deny-terminate");
        var s = new DeleteSession([f], new YesPrompts());
        Assert.False(s.DeleteAll());
        var asIfAllowed = new LockingProcess(h.Pid, h.StartTimeUtc, "dotnet.exe", "dotnet.exe", null, [f], Killability.Allowed, null);
        s.EndAndRetry([asIfAllowed]);
        Assert.False(h.HasExited);
        Assert.Single(s.Remaining);
        Assert.NotEqual(Killability.Allowed, s.Lockers.Single(x => x.Pid == h.Pid).Killability);
    }
}

public class DeleteSessionAdjustTests
{
    // Review 14: a refusal is remembered across "重新檢查" for the same process identity only.
    [Fact]
    public void Adjust_RemembersRefusal_ForSameIdentityOnly()
    {
        var start = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);
        var denied = new Dictionary<(int, DateTime), string> { [(7, start)] = "存取被拒。" };
        LockingProcess P(DateTime st) => new(7, st, "a.exe", "a.exe", null, [@"C:\x"], Killability.Allowed, null);

        var same = DeleteSession.Adjust([P(start)], denied, false, false).Single();
        Assert.Equal(Killability.Denied, same.Killability);
        Assert.Equal("結束時被拒絕：存取被拒。", same.Reason);

        var reused = DeleteSession.Adjust([P(start.AddSeconds(1))], denied, false, false).Single();
        Assert.Equal(Killability.Allowed, reused.Killability);
    }
}

public class DeleteSessionRulesTests
{
    private static LockingProcess Explorer() => new(1, DateTime.UtcNow, "explorer.exe", "檔案總管", null, [@"C:\x"], Killability.Allowed, null);

    // Review 12: an elevated run with nobody waiting to restart Explorer as a normal user
    // must not end Explorer at all.
    [Fact]
    public void ElevatedWithoutParent_ExplorerNotAllowed()
    {
        var p = DeleteSession.Adjust([Explorer()], new Dictionary<(int, DateTime), string>(), elevated: true, parentRestoresExplorer: false).Single();
        Assert.NotEqual(Killability.Allowed, p.Killability);
        Assert.False(string.IsNullOrEmpty(p.Reason));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ExplorerAllowed_WhenItCanBeRestored(bool elevated, bool parentRestores)
        => Assert.Equal(Killability.Allowed, DeleteSession.Adjust([Explorer()], new Dictionary<(int, DateTime), string>(), elevated, parentRestores).Single().Killability);
}

public sealed class DeleteSessionRound2Tests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    private sealed class YesPrompts : IPrompts
    {
        public bool ConfirmForceKill(LockingProcess p) => true;
        public bool ConfirmKillExplorer() => true;
    }

    // Review 2-03: refused items are not searched for lockers and nobody gets ended for them.
    [Fact]
    public void RefusedItems_AreKeptApart_FromLockedOnes()
    {
        var locked = tmp.File("locked.txt");
        var refused = tmp.File("x") + ".";
        using var h = Holder.Start("hold", locked);
        var s = new DeleteSession([locked, refused], new YesPrompts());
        Assert.False(s.DeleteAll());
        Assert.Equal([locked], s.Remaining);
        Assert.True(s.Refused.ContainsKey(refused));
    }

    [Fact]
    public void OnlyRefusedItems_StillNotComplete()
    {
        var s = new DeleteSession([tmp.File("x") + "."], new YesPrompts());
        Assert.False(s.DeleteAll());
        Assert.Empty(s.Remaining);
        Assert.False(s.Done);
    }

    // Redesign after review 2-01/2-09: the administrator-mode run only ends programs.
    [Fact]
    public void EndOnly_EndsProgramButNeverDeletes()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var s = new DeleteSession([f], new YesPrompts()) { EndOnly = true };
        Assert.False(s.DeleteAll());
        s.FindLockers();
        s.EndAndRetry(s.Lockers.Where(x => x.Pid == h.Pid).ToList());
        Assert.True(h.WaitForExit(3000));
        Assert.True(File.Exists(f));
        Assert.Equal([f], s.Remaining);
        Assert.DoesNotContain(s.Lockers, x => x.Pid == h.Pid);
    }
}

public class DeleteSessionRound3Tests
{
    private sealed class NoPrompts : IPrompts
    {
        public bool ConfirmForceKill(LockingProcess p) => false;
        public bool ConfirmKillExplorer() => false;
    }

    // Review 3-01: any run with admin rights only ends programs, whichever way it started.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ForProcess_ElevatedMeansEndOnly(bool elevated, bool expectedEndOnly)
        => Assert.Equal(expectedEndOnly, DeleteSession.ForProcess([@"C:\x"], new NoPrompts(), elevated, () => false).EndOnly);
}

public sealed class DeleteSessionRound4Tests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    private sealed class Prompts(bool force) : IPrompts
    {
        public bool ConfirmForceKill(LockingProcess p) => force;
        public bool ConfirmKillExplorer() => false;
    }

    // Review 4-01: declining the force prompt means that program was not ended.
    [Fact]
    public void EndAndRetry_ReportsWhetherEverySelectedProgramEnded()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var declined = new DeleteSession([f], new Prompts(false)) { EndOnly = true };
        declined.FindLockers();
        Assert.False(declined.EndAndRetry(declined.Lockers.Where(x => x.Pid == h.Pid).ToList()));

        var accepted = new DeleteSession([f], new Prompts(true)) { EndOnly = true };
        accepted.FindLockers();
        Assert.True(accepted.EndAndRetry(accepted.Lockers.Where(x => x.Pid == h.Pid).ToList()));
    }

    // Review 4-03: unsafe paths are set aside in every mode, before any lookup.
    [Fact]
    public void EndOnly_SetsUnsafePathsAside_BeforeLookup()
    {
        var s = new DeleteSession([tmp.File("x") + "."], new Prompts(false)) { EndOnly = true };
        Assert.Empty(s.Remaining);
        Assert.Single(s.Refused);
    }
}

public sealed class DeleteSessionRound7Tests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 7-01: a restore that throws after a late exit must not take the program down.
    [Fact]
    public void LateExitWatch_SurvivesAThrowingRestore()
    {
        var h = Holder.Start("hold", tmp.File("a.txt"));
        bool called = false;
        var watch = DeleteSession.RestoreAfterExit(h.Pid, h.StartTimeUtc, TimeSpan.FromSeconds(10),
            () => { called = true; throw new InvalidOperationException("explorer.exe would not start"); });
        h.Dispose();                              // the process exits now
        Assert.True(watch.Join(TimeSpan.FromSeconds(10)));
        Assert.True(called);                      // and we are still here
    }
}
