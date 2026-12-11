using System.Diagnostics;

namespace ProxyDelete.Tests;

public sealed class HandleProbeTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    [Fact]
    public void Find_LockedFile()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        Assert.Contains(HandleProbe.Find([f]), x => x.Pid == h.Pid);
    }

    [Fact]
    public void Find_FileInsideFolder()
    {
        var d = tmp.Dir("d");
        var f = tmp.File(@"d\sub\a.txt");
        using var h = Holder.Start("hold", f);
        var hit = Assert.Single(HandleProbe.Find([d]), x => x.Pid == h.Pid);
        Assert.Equal(PathMatch.Normalize(f), hit.HeldPath, ignoreCase: true);
    }

    [Fact]
    public void Find_ProcessStandingInFolder()
    {
        var d = tmp.Dir("d");
        using var h = Holder.Start("cwd", d);
        Assert.Contains(HandleProbe.Find([d]), x => x.Pid == h.Pid);
    }

    [Fact]
    public void Find_ChinesePath()
    {
        var f = tmp.File(@"測試 資料夾\報告.txt");
        using var h = Holder.Start("hold", f);
        Assert.Contains(HandleProbe.Find([f]), x => x.Pid == h.Pid);
    }

    [Fact]
    public void Find_DeepPathOver260()
    {
        var rel = string.Join('\\', Enumerable.Repeat(new string('d', 40), 8)) + @"\a.txt";
        var f = tmp.File(rel);
        Assert.True(f.Length > 260);
        using var h = Holder.Start("hold", f);
        Assert.Contains(HandleProbe.Find([tmp.Path]), x => x.Pid == h.Pid);
    }

    [Fact]
    public void Find_ExcludesSelf()
    {
        var f = tmp.File("a.txt");
        using var s = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.DoesNotContain(HandleProbe.Find([f]), x => x.Pid == Environment.ProcessId);
    }

    [Fact]
    public void Find_UnlockedFile_Empty()
    {
        var f = tmp.File("a.txt");
        Assert.Empty(HandleProbe.Find([f]));
    }

    [Fact]
    public void Find_UnderThreeSeconds()
    {
        var f = tmp.File("a.txt");
        var sw = Stopwatch.StartNew();
        HandleProbe.Find([f]);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), sw.Elapsed.ToString());
    }

    [Fact]
    public void ImageProbe_FindsExeRunningFromFolder()
    {
        using var h = Holder.StartCopiedExe(tmp.Dir("bin"), "cwd", @"C:\");
        Assert.Contains(ImageProbe.Find([tmp.Path]), x => x.Pid == h.Pid);
    }
}

public sealed class HandleProbeCompletenessTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 2-05: the scan says whether it saw everything.
    [Fact]
    public void NormalScan_IsComplete()
    {
        var f = tmp.File("a.txt");
        using var h = Holder.Start("hold", f);
        var hits = HandleProbe.Find([f], out bool complete);
        Assert.True(complete);
        Assert.Contains(hits, x => x.Pid == h.Pid);
    }
}
