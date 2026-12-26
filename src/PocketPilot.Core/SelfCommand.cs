using System.Reflection;

namespace PocketPilot.Core;

/// <summary>
/// Builds command lines that invoke the current PocketPilot executable.
/// </summary>
public static class SelfCommand
{
    /// <summary>
    /// Builds a command prefix for invoking the currently running PocketPilot executable again.
    /// Executable and assembly paths are quoted to keep spaces within each path argument.
    /// When hosted by <c>dotnet</c>, the entry assembly is included so the command can be rerun.
    /// </summary>
    /// <param name="arguments">Arguments appended to the executable prefix.</param>
    public static string Build(params string[] arguments)
    {
        string exe = Environment.ProcessPath ?? "PocketPilot";
        string name = Path.GetFileNameWithoutExtension(exe);
        string entry = Assembly.GetEntryAssembly()?.Location ?? Assembly.GetExecutingAssembly().Location;
        string prefix = string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{exe}\" \"{entry}\""
            : $"\"{exe}\"";
        return arguments.Length == 0 ? prefix : prefix + " " + string.Join(' ', arguments);
    }
}
