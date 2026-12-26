namespace PocketPilot.Core;

/// <summary>
/// Small console logger used across PocketPilot components.
/// </summary>
public static class Log
{
    private static readonly bool DebugEnabled =
        Environment.GetEnvironmentVariable("AGENT_REMOTE_DEBUG") == "1";
    /// <summary>
    /// Writes a timestamped informational message to standard output.
    /// Messages are emitted regardless of the debug environment setting.
    /// Use this for normal runtime status that should be visible in a console.
    /// </summary>
    public static void Info(string message)
        => Console.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] {message}");
    /// <summary>
    /// Writes a timestamped error message to standard error.
    /// Messages are emitted regardless of the debug environment setting.
    /// The output includes an error marker for console readers.
    /// </summary>
    public static void Error(string message)
        => Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] ERROR {message}");
    /// <summary>
    /// Writes a timestamped diagnostic message when <c>AGENT_REMOTE_DEBUG=1</c>.
    /// With the variable unset, the call produces no output.
    /// Debug output is sent to standard error to remain separate from normal status output.
    /// </summary>
    public static void Debug(string message)
    {
        if (DebugEnabled) Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] debug {message}");
    }
}
