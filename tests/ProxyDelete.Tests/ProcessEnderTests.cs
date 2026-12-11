namespace ProxyDelete.Tests;

public sealed class ProcessEnderTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    [Fact]
    public void Graceful_WindowThatCloses_Exits()
    {
        using var h = Holder.Start("window", tmp.File("a.txt"));
        Assert.Equal(CloseOutcome.Exited, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Graceful_WindowThatRefuses_StillRunning_ThenForceKillWorks()
    {
        using var h = Holder.Start("window", tmp.File("a.txt"), "--ignore-close");
        Assert.Equal(CloseOutcome.StillRunning, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc, TimeSpan.FromSeconds(1)));
        Assert.Null(ProcessEnder.ForceKill(h.Pid, h.StartTimeUtc));
        Assert.True(h.WaitForExit(3000));
    }

    [Fact]
    public void Graceful_NoWindow_ReportsNoWindows()
    {
        using var h = Holder.Start("hold", tmp.File("a.txt"));
        Assert.Equal(CloseOutcome.NoWindows, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc, TimeSpan.FromSeconds(1)));
        Assert.False(h.HasExited);
    }

    [Fact]
    public void AlreadyExited_IsGone_AndKillIsNoop()
    {
        var h = Holder.Start("hold", tmp.File("a.txt"));
        int pid = h.Pid;
        var st = h.StartTimeUtc;
        h.Dispose();
        Assert.Equal(CloseOutcome.AlreadyGone, ProcessEnder.TryCloseGracefully(pid, st, TimeSpan.FromSeconds(1)));
        Assert.Null(ProcessEnder.ForceKill(pid, st));
    }

    [Fact]
    public void WrongStartTime_DoesNotKill()
    {
        using var h = Holder.Start("hold", tmp.File("a.txt"));
        Assert.Equal(CloseOutcome.Replaced, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc.AddMinutes(-5), TimeSpan.FromSeconds(1)));
        Assert.Null(ProcessEnder.ForceKill(h.Pid, h.StartTimeUtc.AddMinutes(-5)));
        Assert.False(h.WaitForExit(500));
    }
}

public sealed class ProcessEnderIdentityTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 02: identity must match exactly, not within a second.
    [Fact]
    public void StartTimeOffByOneTick_DoesNotKill()
    {
        using var h = Holder.Start("hold", tmp.File("a.txt"));
        var wrong = h.StartTimeUtc.AddTicks(1);
        Assert.Equal(CloseOutcome.Replaced, ProcessEnder.TryCloseGracefully(h.Pid, wrong, TimeSpan.FromSeconds(1)));
        Assert.Null(ProcessEnder.ForceKill(h.Pid, wrong));
        Assert.False(h.WaitForExit(500));
    }

    // Review 14: a refused kill must come back as an error, not as success.
    [Fact]
    public void ForceKill_Refused_ReturnsError()
    {
        using var h = Holder.Start("hold", tmp.File("a.txt"), "--deny-terminate");
        Assert.False(string.IsNullOrEmpty(ProcessEnder.ForceKill(h.Pid, h.StartTimeUtc)));
        Assert.False(h.HasExited);
    }
}

public sealed class ProcessEnderAcceptedTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 6-02: "Windows accepted the end request" is told apart from "refused".
    [Fact]
    public void ForceKill_SaysWhetherTheRequestWasAccepted()
    {
        using var ok = Holder.Start("hold", tmp.File("a.txt"));
        Assert.Null(ProcessEnder.ForceKill(ok.Pid, ok.StartTimeUtc, out bool accepted));
        Assert.True(accepted);

        using var refused = Holder.Start("hold", tmp.File("b.txt"), "--deny-terminate");
        Assert.NotNull(ProcessEnder.ForceKill(refused.Pid, refused.StartTimeUtc, out accepted));
        Assert.False(accepted);
    }
}
