using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace PocketPilot.Handoff;

/// <summary>Closes a PC Claude process and restores the terminal modes its TUI enabled.</summary>
public static class TerminalReset
{
    // Disable mouse tracking (1000/1002/1003/1006/1015), focus reporting (1004),
    // bracketed paste (2004) and make sure the cursor is visible again.
    private const string Sequence =
        "\x1b[?1000l\x1b[?1002l\x1b[?1003l\x1b[?1006l\x1b[?1015l\x1b[?1004l\x1b[?2004l\x1b[?25h";

    /// <summary>Stops the PC agent process and resets the terminal it was running in.</summary>
    public static void CloseProcess(int pid)
    {
        try
        {
            if (OperatingSystem.IsWindows()) CloseWindows(pid);
            else CloseUnix(pid);
        }
        catch (Exception ex)
        {
            Log.Debug($"close pc process {pid}: {ex.Message}");
        }
    }

    /// <summary>Stops the PC Claude process and resets the terminal it was running in.</summary>
    public static void CloseClaudeProcess(int pid) => CloseProcess(pid);

    /// <summary>Waits for the agent process to exit, then resets terminal modes from the attached console.</summary>
    public static int RunHelper(string[] args)
    {
        int pid = ParsePid(args);
        if (pid <= 0 || !OperatingSystem.IsWindows()) return 1;

        FreeConsole();
        if (!AttachConsole((uint)pid))
        {
            Log.Debug($"reset-tty could not attach to console of {pid}");
            return 1;
        }

        try
        {
            // Tell the bot we are attached to the console before it kills Claude.
            Console.Out.WriteLine("attached");
            Console.Out.Flush();

            try
            {
                using Process target = Process.GetProcessById(pid);
                target.WaitForExit(15000);
            }
            catch (ArgumentException)
            {
                // Already exited.
            }

            // Let the shell draw its prompt before restoring the terminal.
            Thread.Sleep(300);
            WriteToConsole(Sequence);
            return 0;
        }
        finally
        {
            FreeConsole();
        }
    }

    /// <summary>Closes Claude on Windows using a helper that can attach to the user's console.</summary>
    private static void CloseWindows(int pid)
    {
        Process? helper = StartHelper(pid);
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (!process.HasExited) process.Kill(entireProcessTree: false);
            process.WaitForExit(10000);
        }
        catch (Exception ex)
        {
            Log.Debug($"handoff close pc process: {ex.Message}");
        }
        finally
        {
            helper?.Dispose();
        }
    }

    /// <summary>Starts the reset-tty helper and waits until it reports it attached.</summary>
    private static Process? StartHelper(int pid)
    {
        string exe = Environment.ProcessPath ?? "PocketPilot";
        ProcessStartInfo psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        psi.ArgumentList.Add("reset-tty");
        psi.ArgumentList.Add("--pid");
        psi.ArgumentList.Add(pid.ToString());

        Process? helper = null;
        try
        {
            helper = Process.Start(psi);
            if (helper is null) return null;
            Task<string?> read = helper.StandardOutput.ReadLineAsync();
            if (read.Wait(3000) && string.Equals(read.Result, "attached", StringComparison.Ordinal))
                return helper;

            Log.Debug("reset-tty helper did not attach to a console; skipping terminal reset");
            try { if (!helper.HasExited) helper.Kill(); } catch { /* best effort */ }
            helper.Dispose();
            return null;
        }
        catch (Exception ex)
        {
            Log.Debug($"reset-tty helper failed: {ex.Message}");
            helper?.Dispose();
            return null;
        }
    }

    /// <summary>Closes Claude on Unix with SIGTERM, then resets its terminal.</summary>
    private static void CloseUnix(int pid)
    {
        string? tty = ResolveUnixTty(pid);

        SendSignal("TERM", pid);
        if (!WaitForExit(pid, 3000))
        {
            SendSignal("KILL", pid);
            WaitForExit(pid, 2000);
        }

        if (tty is not null)
        {
            try
            {
                using FileStream stream = new FileStream(tty, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                byte[] bytes = Encoding.UTF8.GetBytes(Sequence);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
            catch (Exception ex)
            {
                Log.Debug($"could not reset terminal {tty}: {ex.Message}");
            }
        }
    }

    /// <summary>Finds the terminal device of a process.</summary>
    private static string? ResolveUnixTty(int pid)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                foreach (string fd in new[] { "0", "1", "2" })
                {
                    string link = $"/proc/{pid}/fd/{fd}";
                    if (!File.Exists(link)) continue;
                    FileSystemInfo? target = File.ResolveLinkTarget(link, returnFinalTarget: false);
                    string? path = target?.FullName;
                    if (path is not null && (path.StartsWith("/dev/pts/", StringComparison.Ordinal) ||
                                             path.StartsWith("/dev/tty", StringComparison.Ordinal)))
                        return path;
                }
            }

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "ps",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add("tty=");
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add(pid.ToString());
            using Process? ps = Process.Start(psi);
            if (ps is null) return null;
            string tty = ps.StandardOutput.ReadToEnd().Trim();
            ps.WaitForExit(2000);
            if (tty.Length == 0 || tty == "?" || tty == "??") return null;
            if (tty.StartsWith('/')) return tty;
            if (tty.StartsWith("pts/", StringComparison.Ordinal)) return "/dev/" + tty;
            return "/dev/" + tty;
        }
        catch (Exception ex)
        {
            Log.Debug($"could not find tty for {pid}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Sends a signal with the kill utility.</summary>
    private static void SendSignal(string signal, int pid)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "/bin/kill",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-" + signal);
            psi.ArgumentList.Add(pid.ToString());
            using Process? p = Process.Start(psi);
            p?.WaitForExit(2000);
        }
        catch (Exception ex)
        {
            Log.Debug($"kill -{signal} {pid} failed: {ex.Message}");
        }
    }

    /// <summary>Waits for a process to exit.</summary>
    private static bool WaitForExit(int pid, int timeoutMs)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using Process process = Process.GetProcessById(pid);
                if (process.HasExited) return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }

    /// <summary>Reads the --pid argument.</summary>
    private static int ParsePid(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--pid" && int.TryParse(args[i + 1], out int pid) && pid > 0)
                return pid;
        }
        return 0;
    }

    /// <summary>Writes the reset sequence to the attached console.</summary>
    private static void WriteToConsole(string text)
    {
        const uint GenericWrite = 0x40000000;
        const uint ShareReadWrite = 0x00000003;
        const uint OpenExisting = 3;
        const uint EnableVirtualTerminalProcessing = 0x0004;

        IntPtr handle = CreateFileW("CONOUT$", GenericWrite, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return;
        try
        {
            if (GetConsoleMode(handle, out uint mode))
                SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
            WriteConsoleW(handle, text, (uint)text.Length, out _, IntPtr.Zero);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteConsoleW(
        IntPtr hConsoleOutput, string lpBuffer, uint nNumberOfCharsToWrite,
        out uint lpNumberOfCharsWritten, IntPtr lpReserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
