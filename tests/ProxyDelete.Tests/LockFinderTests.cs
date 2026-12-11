using System.Diagnostics;

namespace ProxyDelete.Tests;

public sealed class LockFinderTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    [Fact]
    public void Rm_FindsHolderOfFile()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        Assert.Contains(RestartManagerProbe.Find([f]), x => x.Pid == h.Pid);
    }

    [Fact]
    public void ListFiles_IncludesHiddenAndSystem()
    {
        var f = tmp.File(@"d\h.txt");
        File.SetAttributes(f, FileAttributes.Hidden | FileAttributes.System);
        Assert.Contains(RestartManagerProbe.ListFiles(tmp.Path, 100), x => x.EndsWith("h.txt"));
    }

    [Fact]
    public void ListFiles_DoesNotFollowJunction()
    {
        using var other = new TempDir();
        other.File("outside.txt");
        var junction = Path.Combine(tmp.Path, "j");
        // symlinks need extra privileges, junctions don't
        Process.Start("cmd", $"/c mklink /J \"{junction}\" \"{other.Path}\"")!.WaitForExit();
        Assert.True(Directory.Exists(junction));
        Assert.DoesNotContain(RestartManagerProbe.ListFiles(tmp.Path, 100), x => x.EndsWith("outside.txt"));
    }

    [Fact]
    public void ListFiles_OverMax_ReturnsEmpty()
    {
        for (int i = 0; i < 6; i++) tmp.File($"f{i}.txt");
        Assert.Empty(RestartManagerProbe.ListFiles(tmp.Path, 5));
    }

    [Fact]
    public void Find_MergesSameProcessOnce()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var p = Assert.Single(LockFinder.Find([f]), x => x.Pid == h.Pid);
        Assert.Equal(Killability.Allowed, p.Killability);
        Assert.Equal(h.StartTimeUtc, p.StartTimeUtc, TimeSpan.FromSeconds(1));
        Assert.Contains(PathMatch.Normalize(f), p.HeldPaths, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Find_FolderHeldByCwd_ListsFolderAsHeld()
    {
        var d = tmp.Dir("d");
        using var h = Holder.Start("cwd", d);
        Assert.Contains(LockFinder.Find([d]), x => x.Pid == h.Pid);
    }

    [Fact] public void Classify_Kernel() => Assert.Equal(Killability.Kernel, LockFinder.Classify(pid: 4, sessionId: 0, rmAppType: null, isProtected: false).Killability);
    [Fact] public void Classify_Session0IsService() => Assert.Equal(Killability.Service, LockFinder.Classify(1234, 0, null, false).Killability);
    [Fact] public void Classify_RmService() => Assert.Equal(Killability.Service, LockFinder.Classify(1234, 1, 3, false).Killability);
    [Fact] public void Classify_RmCritical() => Assert.Equal(Killability.Critical, LockFinder.Classify(1234, 1, 1000, false).Killability);
    [Fact] public void Classify_Protected() => Assert.Equal(Killability.Protected, LockFinder.Classify(1234, 1, null, true).Killability);
    [Fact] public void Classify_Normal_IsAllowedWithNoReason() => Assert.Equal((Killability.Allowed, (string?)null), LockFinder.Classify(1234, 1, 1, false));
}

public sealed class LockFinderIdentityTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 01: every piece of evidence carries the start time of the process it came from.
    [Fact]
    public void Probes_RecordStartTimeOfHolder()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        Assert.Contains(HandleProbe.Find([f]), x => x.Pid == h.Pid && x.StartTimeUtc == h.StartTimeUtc);
        Assert.Contains(RestartManagerProbe.Find([f]), x => x.Pid == h.Pid && x.StartTimeUtc == h.StartTimeUtc);
    }

    // Review 01: evidence from a process that is gone must not stick to whoever has its PID now.
    [Fact]
    public void Assemble_DropsEvidenceWhosePidNowBelongsToAnotherProcess()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var stale = new ProbeHit(h.Pid, h.StartTimeUtc.AddTicks(-1), PathMatch.Normalize(f));
        Assert.Empty(LockFinder.Assemble([stale], [], []));
        var fresh = new ProbeHit(h.Pid, h.StartTimeUtc, PathMatch.Normalize(f));
        Assert.Single(LockFinder.Assemble([fresh], [], []));
    }

    // Review 05: a sensitive process reported by Restart Manager is shown but never opened.
    [Fact]
    public void Assemble_SensitiveProcess_IsNotOpenedAndNotKillable()
    {
        int lsass = System.Diagnostics.Process.GetProcessesByName("lsass")[0].Id;
        var rm = new RmHit(lsass, DateTime.UtcNow, "lsass", null, 0, 0, @"C:\x");
        var p = Assert.Single(LockFinder.Assemble([], [], [rm]));
        Assert.NotEqual(Killability.Allowed, p.Killability);
        Assert.Null(p.ImagePath);
    }

    // Review 05 / 2-02: when we cannot confirm a process is safe, do not open it for handles;
    // when we can, the checked handle stays open so the PID cannot change hands meanwhile.
    [Fact]
    public void TryOpenSafe_FailsClosed_AndHoldsCheckedHandle()
    {
        using var h = Holder.Start("hold", tmp.File("a.txt"));
        Assert.True(SensitiveProcesses.TryOpenSafe(h.Pid, "dotnet", out var checkedHandle, out var start));
        try
        {
            Assert.Equal(h.StartTimeUtc, start);
            Assert.Equal(start, ProcessIdentity.StartTime(checkedHandle));
        }
        finally { ProcessIdentity.CloseHandle(checkedHandle); }
        Assert.False(SensitiveProcesses.TryOpenSafe(4, "System", out _, out _));
        Assert.False(SensitiveProcesses.TryOpenSafe(h.Pid, "lsass", out _, out _));   // name says sensitive
        Assert.False(SensitiveProcesses.TryOpenSafe(h.Pid, "notepad", out _, out _)); // name does not match the real exe
        Assert.False(SensitiveProcesses.TryOpenSafe(999_999_999, "ghost", out _, out _));
    }
}

public sealed class LockFinderJunctionTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 5-02: a selected junction is the link itself; programs using its destination are not its lockers.
    [Fact]
    public void SelectedJunction_DestinationHolderIsNotListed()
    {
        using var other = new TempDir();
        var inside = other.File("held.txt");
        var j = Path.Combine(tmp.Path, "j");
        System.Diagnostics.Process.Start("cmd", $"/c mklink /J \"{j}\" \"{other.Path}\"")!.WaitForExit();
        using var h = Holder.Start("hold", inside);
        Assert.DoesNotContain(RestartManagerProbe.Find([j]), x => x.Pid == h.Pid);
        Assert.DoesNotContain(LockFinder.Find([j]), x => x.Pid == h.Pid);
    }
}
