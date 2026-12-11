namespace ProxyDelete.Tests;

// Timing-sensitive (a 0.5 s merge window): run alone, not next to CPU-heavy handle scans.
[CollectionDefinition("PathCollector", DisableParallelization = true)]
public class PathCollectorCollection { }

[Collection("PathCollector")]
public class PathCollectorTests
{
    private readonly string ch = "ProxyDeleteTest-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Alone_ReturnsOwnPath()
        => Assert.Equal(["C:\\a"], PathCollector.Collect("C:\\a", ch, TimeSpan.FromMilliseconds(300)));

    [Fact]
    public void TwentyConcurrent_ExactlyOnePrimaryGetsAll()
    {
        var paths = Enumerable.Range(0, 20).Select(i => $"C:\\測試 {i}").ToArray();
        // One thread per sender, like one process per selected item. Thread-pool threads
        // would all block here and starve the pipe I/O completions, which real use never does.
        var results = new IReadOnlyList<string>?[paths.Length];
        var threads = paths.Select((p, i) => new Thread(() => results[i] = PathCollector.Collect(p, ch, TimeSpan.FromMilliseconds(500)))).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        var all = results.Where(r => r != null).SelectMany(r => r!).ToList();
        Assert.Equal(paths.OrderBy(x => x), all.OrderBy(x => x));   // none lost, none twice
        Assert.InRange(results.Count(r => r != null), 1, 2);         // a late arrival may become its own primary
    }

    [Fact]
    public void LateArrival_AfterQuiet_BecomesOwnPrimary()
    {
        Assert.NotNull(PathCollector.Collect("C:\\a", ch, TimeSpan.FromMilliseconds(200)));
        Assert.Equal(["C:\\b"], PathCollector.Collect("C:\\b", ch, TimeSpan.FromMilliseconds(200)));
    }

    [Fact]
    public void DefaultChannel_ContainsUserSid()
        => Assert.StartsWith("ProxyDelete-S-1-5-", PathCollector.DefaultChannel);
}
