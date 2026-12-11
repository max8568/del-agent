using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace ProxyDelete;

/// Explorer starts one ProxyDelete per selected item. The first one to start becomes the
/// primary and gathers the others' paths over a named pipe, so the user gets one window.
public static class PathCollector
{
    // Generous: when Explorer starts many copies at once the machine is busy.
    private static readonly TimeSpan PipeTimeout = TimeSpan.FromSeconds(3);
    private static readonly UTF8Encoding Utf8 = new(false);

    public static string DefaultChannel { get; } = "ProxyDelete-" + WindowsIdentity.GetCurrent().User!.Value;

    /// All gathered paths (own included) when this process is the primary;
    /// null when the path was handed to another process.
    public static IReadOnlyList<string>? Collect(string myPath, string channel, TimeSpan quiet)
    {
        using var mutex = new Mutex(false, @"Local\" + channel);
        if (TryOwn(mutex)) return RunPrimary(myPath, channel, quiet, mutex);
        if (TryHandOff(myPath, channel)) return null;
        // The primary finished collecting before we reached it.
        if (TryOwn(mutex)) return RunPrimary(myPath, channel, quiet, mutex);
        return [myPath];
    }

    private static bool TryOwn(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private static List<string> RunPrimary(string myPath, string channel, TimeSpan quiet, Mutex mutex)
    {
        var paths = new List<string> { myPath };
        try
        {
            var deadline = DateTime.UtcNow + quiet;
            while (true)
            {
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                using var server = new NamedPipeServerStream(channel, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                using (var wait = new CancellationTokenSource(left))
                {
                    try { server.WaitForConnectionAsync(wait.Token).GetAwaiter().GetResult(); }
                    catch (OperationCanceledException) { break; }
                }
                var path = ReadPath(server);
                if (path is null) continue;
                try
                {
                    server.Write([1]);
                    server.Flush();
                    paths.Add(path);
                    deadline = DateTime.UtcNow + quiet;
                }
                catch (IOException) { /* sender gave up; it will handle its own path */ }
            }
        }
        finally { mutex.ReleaseMutex(); }
        return paths;
    }

    private static string? ReadPath(NamedPipeServerStream server)
    {
        using var reader = new StreamReader(server, Utf8, false, 1024, leaveOpen: true);
        using var wait = new CancellationTokenSource(PipeTimeout);
        try
        {
            var line = reader.ReadLineAsync(wait.Token).AsTask().GetAwaiter().GetResult();
            return string.IsNullOrEmpty(line) ? null : line;
        }
        catch (Exception e) when (e is OperationCanceledException or IOException) { return null; }
    }

    private static bool TryHandOff(string myPath, string channel)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", channel, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            client.Connect(PipeTimeout);
            client.Write(Utf8.GetBytes(myPath + "\n"));
            client.Flush();
            var ack = new byte[1];
            using var wait = new CancellationTokenSource(PipeTimeout);
            return client.ReadAsync(ack, wait.Token).AsTask().GetAwaiter().GetResult() == 1 && ack[0] == 1;
        }
        catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
