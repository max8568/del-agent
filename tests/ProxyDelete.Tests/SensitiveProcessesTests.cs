namespace ProxyDelete.Tests;

public class SensitiveProcessesTests
{
    [Theory]
    [InlineData(4, "System", true)]
    [InlineData(0, "Idle", true)]
    [InlineData(100, "lsass", true)]
    [InlineData(100, "LSASS", true)]
    [InlineData(100, "csrss", true)]
    [InlineData(100, "MsMpEng", true)]
    [InlineData(100, "SenseNdr", true)]
    [InlineData(100, "MsSense", true)]
    [InlineData(100, "EXCEL", false)]
    [InlineData(100, "cmd", false)]
    [InlineData(100, "explorer", false)]
    public void ShouldSkip(int pid, string name, bool expected)
        => Assert.Equal(expected, SensitiveProcesses.ShouldSkip(pid, name));
}
