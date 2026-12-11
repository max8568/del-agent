using System.ComponentModel;
using System.Diagnostics;

namespace ProxyDelete.Tests;

public class ElevationTests
{
    [Fact]
    public void PathsFile_RoundTrip()
    {
        string[] p = [@"C:\測試 資料夾\a b.txt", @"D:\x"];
        var (f, hash) = Elevation.WritePathsFile(p);
        try { Assert.Equal(p, Elevation.ReadPathsFile(f, hash)); }
        finally { File.Delete(f); }
    }

    // Review 04: the hash covers exactly the bytes written, not a re-read of the file.
    [Fact]
    public void WritePathsFile_HashIsOfWrittenBytes()
    {
        var (f, hash) = Elevation.WritePathsFile([@"D:\a"]);
        try { Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))), hash); }
        finally { File.Delete(f); }
    }

    // The file sits in %TEMP%, so any same-user program could rewrite it before the
    // elevated instance reads it; the hash travels on the command line UAC approved.
    [Fact]
    public void PathsFile_Tampered_IsRejected()
    {
        var (f, hash) = Elevation.WritePathsFile([@"D:\mine.txt"]);
        try
        {
            File.WriteAllText(f, @"C:\Windows\System32\important.dll");
            Assert.Throws<InvalidDataException>(() => Elevation.ReadPathsFile(f, hash));
        }
        finally { File.Delete(f); }
    }

    // Review 04: the elevated reader must never delete what the path points to.
    [Fact]
    public void ReadPathsFile_LeavesFileInPlace()
    {
        var (f, hash) = Elevation.WritePathsFile([@"D:\a"]);
        try
        {
            Elevation.ReadPathsFile(f, hash);
            Assert.True(File.Exists(f));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void ReadPathsFile_TooLarge_IsRejected()
    {
        var f = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(f, new byte[Elevation.MaxPathsFileBytes + 1]);
            Assert.Throws<InvalidDataException>(() => Elevation.ReadPathsFile(f, "00"));
        }
        finally { File.Delete(f); }
    }

    // Review 04: the normal-rights side removes the file whatever happens.
    [Fact]
    public void RunElevatedAndWait_RemovesFile_WhenUserCancels()
    {
        string? file = null;
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, psi =>
        {
            file = psi.Arguments.Split('"')[1];
            Assert.True(File.Exists(file));
            throw new Win32Exception(1223);
        });
        Assert.False(run.Started);
        Assert.Null(run.Error);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void RunElevatedAndWait_RemovesFile_AfterChildExits()
    {
        string? file = null;
        bool started = false;
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => started = true, psi =>
        {
            file = psi.Arguments.Split('"')[1];
            return Process.Start(new ProcessStartInfo("cmd", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
        });
        Assert.True(run.Started);
        Assert.True(started);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void TestHost_IsNotElevated() => Assert.False(Elevation.IsElevated());
}

public class ElevationHandBackTests
{
    // Review 3-02: only an explicit hand-back (exit code 0) lets the parent delete.
    [Theory]
    [InlineData(0, true)] [InlineData(3, false)] [InlineData(1, false)]
    public void HandedBack_OnlyOnZero(int exitCode, bool expected)
    {
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, _ =>
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c exit {exitCode}") { UseShellExecute = false, CreateNoWindow = true }));
        Assert.Equal(expected, run.HandedBack);
    }
}

public class ElevationRestoreSignalTests
{
    // Review 5-01: the elevated run can ask for Explorer to be restored before it exits.
    [Fact]
    public void RestoreRequest_IsServedWhileChildStillRuns()
    {
        var restoredAt = DateTime.MaxValue;
        DateTime exitedAt = DateTime.MinValue;
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, psi =>
        {
            var name = psi.Arguments.Split("--restore-event ")[1].Split(' ')[0];
            var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c ping -n 3 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true })!;
            child.EnableRaisingEvents = true;
            child.Exited += (_, _) => exitedAt = DateTime.UtcNow;
            new Thread(() => { Thread.Sleep(200); EventWaitHandle.OpenExisting(name).Set(); }) { IsBackground = true }.Start();
            return child;
        }, onRestoreExplorer: () => restoredAt = DateTime.UtcNow);
        Assert.True(run.Started);
        Assert.True(restoredAt < DateTime.MaxValue);
        Assert.True(restoredAt < exitedAt || exitedAt == DateTime.MinValue);
    }
}

public class ElevationRestoreFailureTests
{
    // Review 6-01: a failing restore must not end the watch over the elevated run.
    [Fact]
    public void RestoreThatThrows_StillWaitsForChild_AndReportsIt()
    {
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, psi =>
        {
            var name = psi.Arguments.Split("--restore-event ")[1].Split(' ')[0];
            var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c ping -n 2 127.0.0.1 >nul & exit 0") { UseShellExecute = false, CreateNoWindow = true })!;
            new Thread(() => { Thread.Sleep(100); EventWaitHandle.OpenExisting(name).Set(); }) { IsBackground = true }.Start();
            return child;
        }, onRestoreExplorer: () => throw new InvalidOperationException("shell broke"));
        Assert.True(run.Started);
        Assert.True(run.HandedBack);
        Assert.Contains("shell broke", run.RestoreError);
    }
}

public class ElevationPendingExplorerTests
{
    // Review 9-01: the parent learns exactly which Explorer is still exiting.
    [Fact]
    public void PendingExplorerIdentity_ReachesTheParent()
    {
        var start = new DateTime(2026, 12, 11, 1, 2, 3, DateTimeKind.Utc);
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, psi =>
        {
            var name = psi.Arguments.Split("--restore-event ")[1].Split(' ')[0];
            Elevation.ReportPendingExplorer(name, 4321, start);
            return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c exit 10") { UseShellExecute = false, CreateNoWindow = true });
        });
        Assert.Equal((4321, start), run.PendingExplorer);
    }

    [Fact]
    public void ClearedReport_MeansNothingPending()
    {
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, psi =>
        {
            var name = psi.Arguments.Split("--restore-event ")[1].Split(' ')[0];
            var st = DateTime.UtcNow;
            Elevation.ReportPendingExplorer(name, 4321, st);
            Elevation.ClearPendingExplorer(name, 4321, st);
            return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
        });
        Assert.Null(run.PendingExplorer);
    }
}

public class ElevationPendingClearTests
{
    // Review 10-01: clearing only removes the record it is about.
    [Fact]
    public void ClearOfAnotherProcess_KeepsTheRecord()
    {
        var shellStart = new DateTime(2026, 12, 11, 1, 0, 0, DateTimeKind.Utc);
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, psi =>
        {
            var name = psi.Arguments.Split("--restore-event ")[1].Split(' ')[0];
            Elevation.ReportPendingExplorer(name, 100, shellStart);
            Elevation.ClearPendingExplorer(name, 200, shellStart.AddSeconds(5));   // a different Explorer exited
            return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
        });
        Assert.Equal((100, shellStart), run.PendingExplorer);
    }

    [Fact]
    public void ClearOfSameProcess_RemovesTheRecord()
    {
        var shellStart = new DateTime(2026, 12, 11, 1, 0, 0, DateTimeKind.Utc);
        var run = Elevation.RunElevatedAndWait([@"D:\a"], () => { }, psi =>
        {
            var name = psi.Arguments.Split("--restore-event ")[1].Split(' ')[0];
            Elevation.ReportPendingExplorer(name, 100, shellStart);
            Elevation.ClearPendingExplorer(name, 100, shellStart);
            return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true });
        });
        Assert.Null(run.PendingExplorer);
    }
}
