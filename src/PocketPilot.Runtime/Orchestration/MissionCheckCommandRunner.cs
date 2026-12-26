using System.Diagnostics;
using System.Text;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Runs one user-authorized check without invoking a command shell.</summary>
public static class MissionCheckCommandRunner
{
    public const int MaximumTimeoutSeconds = 600;
    public const int MaximumOutputCharacters = 8192;
    private static readonly TimeSpan TerminationGracePeriod = TimeSpan.FromSeconds(1);
    private static readonly HashSet<string> ShellExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe", "powershell", "powershell.exe", "pwsh", "pwsh.exe", "bash", "sh", "zsh", "fish", "csh", "tcsh", "nu", "elvish",
    };

    public sealed record Result(int? ExitCode, string Output, bool TimedOut, DateTimeOffset StartedAt, DateTimeOffset CompletedAt);
    private sealed record BoundedText(string Text, bool Truncated);

    public static IReadOnlyList<string> ParseCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException("A prepared check command is required.", nameof(command));
        if (command.Any(character => character == '\0' || character == '\r' || character == '\n'))
            throw new ArgumentException("Check commands cannot contain nulls or line breaks.", nameof(command));

        List<string> arguments = [];
        StringBuilder current = new();
        char quote = '\0';
        bool tokenStarted = false;
        for (int index = 0; index < command.Length; index++)
        {
            char character = command[index];
            if (quote != '\0' && character == '\\' && index + 1 < command.Length && command[index + 1] == quote)
            {
                current.Append(quote);
                index++;
                tokenStarted = true;
                continue;
            }
            if (character is '\'' or '"')
            {
                if (quote == '\0') quote = character;
                else if (quote == character) quote = '\0';
                else current.Append(character);
                tokenStarted = true;
                continue;
            }
            if (char.IsWhiteSpace(character) && quote == '\0')
            {
                if (tokenStarted)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }
                continue;
            }
            current.Append(character);
            tokenStarted = true;
        }

        if (quote != '\0') throw new ArgumentException("Check command contains an unmatched quote.", nameof(command));
        if (tokenStarted) arguments.Add(current.ToString());
        if (arguments.Count == 0 || string.IsNullOrWhiteSpace(arguments[0]))
            throw new ArgumentException("Check command must start with an executable name.", nameof(command));
        return arguments;
    }

    public static async Task<Result> RunAsync(string workingDirectory, string command, TimeSpan timeout, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromSeconds(MaximumTimeoutSeconds))
            throw new ArgumentOutOfRangeException(nameof(timeout), $"Check timeout must be between 1 and {MaximumTimeoutSeconds} seconds.");
        IReadOnlyList<string> arguments = ParseCommand(command);
        ValidateExecutable(arguments[0]);
        string fullWorkingDirectory = Path.GetFullPath(workingDirectory);
        if (!Directory.Exists(fullWorkingDirectory)) throw new DirectoryNotFoundException("The integration candidate directory is unavailable.");

        ProcessStartInfo startInfo = new(arguments[0])
        {
            WorkingDirectory = fullWorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        RemoveSecretEnvironmentVariables(startInfo.Environment);
        foreach (string argument in arguments.Skip(1)) startInfo.ArgumentList.Add(argument);

        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        using Process process = new() { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException("The prepared check process could not be started.");
        using CancellationTokenSource readCancellation = new();
        Task<BoundedText> stdout = ReadBoundedAsync(process.StandardOutput, readCancellation.Token);
        Task<BoundedText> stderr = ReadBoundedAsync(process.StandardError, readCancellation.Token);
        Task exitedAndDrained = Task.WhenAll(process.WaitForExitAsync(), stdout, stderr);
        using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource.CancelAfter(timeout);
        bool timedOut = false;
        try
        {
            await exitedAndDrained.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            TryKill(process);
            readCancellation.Cancel();
            await FinishCleanupAsync(process, exitedAndDrained).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            readCancellation.Cancel();
            await FinishCleanupAsync(process, exitedAndDrained).ConfigureAwait(false);
            throw;
        }

        BoundedText output = stdout.IsCompletedSuccessfully ? stdout.Result : new BoundedText(string.Empty, false);
        BoundedText error = stderr.IsCompletedSuccessfully ? stderr.Result : new BoundedText(string.Empty, false);
        string combined = string.Join(Environment.NewLine, new[] { output.Text, error.Text }.Where(value => !string.IsNullOrWhiteSpace(value)));
        bool truncated = output.Truncated || error.Truncated || combined.Length > MaximumOutputCharacters;
        List<string> markers = [];
        if (truncated)
            markers.Add("[output truncated]");
        if (timedOut)
            markers.Add($"[check timed out after {timeout.TotalSeconds:0} seconds]");
        if (markers.Count > 0)
        {
            string suffix = "\n" + string.Join("\n", markers);
            int contentLimit = Math.Max(0, MaximumOutputCharacters - suffix.Length);
            if (combined.Length > contentLimit) combined = combined[..contentLimit];
            combined += suffix;
        }
        int? exitCode = timedOut || !process.HasExited ? null : process.ExitCode;
        return new Result(exitCode, combined, timedOut, startedAt, DateTimeOffset.UtcNow);
    }

    public static void ValidateExecutable(string executable)
    {
        string fileName = Path.GetFileName(executable);
        if (ShellExecutables.Contains(fileName) ||
            (OperatingSystem.IsWindows() && (fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException("Shell and batch commands cannot run in this check runner. Use a native executable with separate arguments, such as node.exe with npm-cli.js for an npm check.");
    }

    public static void RemoveSecretEnvironmentVariables(IDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string[] secretMarkers = ["API_KEY", "APIKEY", "TOKEN", "SECRET", "PASSWORD", "PASSWD", "ACCESS_KEY", "PRIVATE_KEY", "AUTHORIZATION", "CREDENTIAL"];
        string[] namesToRemove = environment.Keys
            .Where(name => secretMarkers.Any(marker => name.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        foreach (string name in namesToRemove) environment.Remove(name);
    }

    private static async Task<BoundedText> ReadBoundedAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        StringBuilder result = new();
        char[] buffer = new char[1024];
        bool truncated = false;
        while (true)
        {
            int count;
            try
            {
                count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            if (count == 0) break;
            int remaining = MaximumOutputCharacters - result.Length;
            if (remaining > 0) result.Append(buffer, 0, Math.Min(count, remaining));
            if (count > remaining) truncated = true;
        }
        return new BoundedText(result.ToString(), truncated);
    }

    private static async Task FinishCleanupAsync(Process process, Task exitedAndDrained)
    {
        try { await exitedAndDrained.WaitAsync(TerminationGracePeriod).ConfigureAwait(false); }
        catch (TimeoutException) { }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        if (!process.HasExited)
        {
            try { await process.WaitForExitAsync().WaitAsync(TerminationGracePeriod).ConfigureAwait(false); }
            catch (TimeoutException) { }
            catch (InvalidOperationException) { }
        }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
