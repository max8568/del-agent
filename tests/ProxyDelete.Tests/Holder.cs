using System.Diagnostics;

namespace ProxyDelete.Tests;

/// Starts tests/LockHolder and waits for it to print READY.
public sealed class Holder : IDisposable
{
    private readonly Process _process;

    public int Pid => _process.Id;
    public DateTime StartTimeUtc { get; }
    public bool HasExited => _process.HasExited;

    private Holder(Process process)
    {
        _process = process;
        StartTimeUtc = ProcessIdentity.StartTimeOf(process.Id) ?? throw new InvalidOperationException("no start time");
    }

    private static string HolderDll => Path.Combine(AppContext.BaseDirectory, "LockHolder.dll");

    public static Holder Start(params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false };
        psi.ArgumentList.Add(HolderDll);
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Launch(psi);
    }

    /// Copies the LockHolder build output into destDir and runs LockHolder.exe from there.
    public static Holder StartCopiedExe(string destDir, params string[] args)
    {
        var srcDir = Path.GetDirectoryName(HolderDll)!;
        foreach (var name in new[] { "LockHolder.exe", "LockHolder.dll", "LockHolder.runtimeconfig.json", "LockHolder.deps.json" })
            File.Copy(Path.Combine(srcDir, name), Path.Combine(destDir, name), overwrite: true);
        var psi = new ProcessStartInfo(Path.Combine(destDir, "LockHolder.exe")) { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Launch(psi);
    }

    private static Holder Launch(ProcessStartInfo psi)
    {
        var p = Process.Start(psi)!;
        var line = p.StandardOutput.ReadLineAsync();
        if (!line.Wait(TimeSpan.FromSeconds(10)) || line.Result != "READY")
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw new InvalidOperationException($"LockHolder did not become ready: {psi.FileName} {string.Join(' ', psi.ArgumentList)}");
        }
        return new Holder(p);
    }

    public bool WaitForExit(int ms) => _process.WaitForExit(ms);

    public void Dispose()
    {
        try { _process.StandardInput.Close(); } catch { }     // lets a --deny-terminate holder exit
        try { if (!_process.WaitForExit(200)) _process.Kill(entireProcessTree: true); _process.WaitForExit(5000); } catch { }
        _process.Dispose();
    }
}
