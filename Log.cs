namespace PocketPilot;

/// <summary>Small console logger used across the app.</summary>
public static class Log
{
    private static readonly bool DebugEnabled =
        Environment.GetEnvironmentVariable("AGENT_REMOTE_DEBUG") == "1";

    /// <summary>Writes an informational message.</summary>
    public static void Info(string message)
        => Console.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] {message}");

    /// <summary>Writes an error message.</summary>
    public static void Error(string message)
        => Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] ERROR {message}");

    /// <summary>Writes a debug message when debugging is enabled.</summary>
    public static void Debug(string message)
    {
        if (DebugEnabled) Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] debug {message}");
    }
}
