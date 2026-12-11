namespace ProxyDelete;

public enum Killability { Allowed, Kernel, Service, Protected, Critical, Denied }

/// A process that holds one of the targets. ProcessName includes ".exe".
/// Reason is the text shown when the process cannot be ended; null when it can.
public sealed record LockingProcess(
    int Pid,
    DateTime StartTimeUtc,
    string ProcessName,
    string DisplayName,
    string? ImagePath,
    IReadOnlyList<string> HeldPaths,
    Killability Killability,
    string? Reason);
