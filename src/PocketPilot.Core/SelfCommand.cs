using System.Reflection;

namespace PocketPilot.Core;

/// <summary>
/// Builds command lines that invoke the current PocketPilot executable.
/// </summary>
public static class SelfCommand
{
    /// <summary>
    /// Performs the Build operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
