namespace PocketPilot.Core;

/// <summary>Small console logger used across PocketPilot components.</summary>
public static class Log
{
    private static readonly bool DebugEnabled =
        Environment.GetEnvironmentVariable("AGENT_REMOTE_DEBUG") == "1";

    public static void Info(string message)
        => Console.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] {message}");

    public static void Error(string message)
        => Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] ERROR {message}");

    public static void Debug(string message)
    {
        if (DebugEnabled) Console.Error.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] debug {message}");
    }
}
