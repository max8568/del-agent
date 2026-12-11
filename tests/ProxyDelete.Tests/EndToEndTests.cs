using System.Diagnostics;

namespace ProxyDelete.Tests;

public sealed class EndToEndTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    private static int RunProxyDelete(string workingDirectory, string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = workingDirectory, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ProxyDelete.dll"));
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        if (!p.WaitForExit(15000))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException("ProxyDelete did not exit within 15 s (a window is probably open)");
        }
        return p.ExitCode;
    }

    // Spec: the tool must not hold the folder it deletes. Explorer may start it with the
    // target itself as the working directory.
    [Fact]
    public void LaunchedWithCwdInsideTarget_StillDeletesIt()
    {
        var d = tmp.Dir("目標 資料夾");
        tmp.File(@"目標 資料夾\a.txt");
        Assert.Equal(0, RunProxyDelete(workingDirectory: d, args: [d]));
        Assert.False(Directory.Exists(d));
    }

    [Fact]
    public async Task ThreeAtOnce_AllDeleted()
    {
        var files = new[] { tmp.File("1.txt"), tmp.File("2.txt"), tmp.File("3.txt") };
        var exits = await Task.WhenAll(files.Select(f => Task.Factory.StartNew(() => RunProxyDelete(tmp.Path, [f]), TaskCreationOptions.LongRunning)));
        Assert.All(exits, e => Assert.Equal(0, e));
        Assert.All(files, f => Assert.False(File.Exists(f)));
    }

    [Fact]
    public void NoArgs_ExitCode2() => Assert.Equal(2, RunProxyDelete(tmp.Path, []));
}
