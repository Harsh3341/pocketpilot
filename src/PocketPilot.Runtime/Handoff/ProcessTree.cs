using System.Diagnostics;
using System.Runtime.InteropServices;
using PocketPilot.Core;

namespace PocketPilot.Runtime.Handoff;

/// <summary>
/// Walks parent processes to find the agent that started a command.
/// Uses native process snapshots on Windows and process metadata on Unix-like systems.
/// Returns zero when no matching ancestor can be identified.
/// </summary>
public static class ProcessTree
{
    private static readonly string[] AgentNames = { "claude", "codex" };
    /// <summary>
    /// Finds a Claude or Codex ancestor, optionally restricted to a specific executable name.
    /// Stops after twelve parent links and returns zero on lookup failure.
    /// </summary>
    public static int FindAgentAncestor(int startPid, string? requiredName = null)
    {
        try
        {
            int pid = startPid;
            for (int depth = 0; depth < 12 && pid > 0; depth++)
            {
                int parent = ParentOf(pid);
                if (parent <= 0 || parent == pid) break;
                string name = NameOf(parent);
                string bare = Path.GetFileNameWithoutExtension(name);
                if (requiredName is not null)
                {
                    if (string.Equals(bare, requiredName, StringComparison.OrdinalIgnoreCase)) return parent;
                }
                else if (AgentNames.Any(a => string.Equals(bare, a, StringComparison.OrdinalIgnoreCase)))
                {
                    return parent;
                }
                pid = parent;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"process ancestry walk failed: {ex.Message}");
        }
        return 0;
    }

    private static int ParentOf(int pid)
    {
        if (OperatingSystem.IsWindows()) return WindowsParentOf(pid);
        if (OperatingSystem.IsLinux()) return LinuxParentOf(pid);
        return PsValue(pid, "ppid=");
    }

    private static string NameOf(int pid)
    {
        if (OperatingSystem.IsWindows()) return WindowsNameOf(pid);
        if (OperatingSystem.IsLinux()) return LinuxNameOf(pid);
        return PsText(pid, "comm=");
    }

    private sealed class ProcessEntry
    {
        /// <summary>
        /// Operating-system process identifier from the captured process snapshot.
        /// </summary>
        public int Pid;
        /// <summary>
        /// Parent process identifier used while walking the ancestry chain.
        /// </summary>
        public int ParentPid;
        /// <summary>
        /// Executable name used to identify supported agent processes.
        /// </summary>
        public string Name = "";
    }

    private static List<ProcessEntry>? Snapshot()
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(0x2, 0);
        if (snapshot == new IntPtr(-1) || snapshot == IntPtr.Zero) return null;
        try
        {
            List<ProcessEntry> entries = new();
            PROCESSENTRY32W entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snapshot, ref entry)) return entries;
            do
            {
                entries.Add(new ProcessEntry
                {
                    Pid = (int)entry.th32ProcessID,
                    ParentPid = (int)entry.th32ParentProcessID,
                    Name = entry.szExeFile ?? "",
                });
            } while (Process32NextW(snapshot, ref entry));
            return entries;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    private static int WindowsParentOf(int pid)
        => Snapshot()?.FirstOrDefault(e => e.Pid == pid)?.ParentPid ?? 0;

    private static string WindowsNameOf(int pid)
        => Snapshot()?.FirstOrDefault(e => e.Pid == pid)?.Name ?? "";

    private static int LinuxParentOf(int pid)
    {
        try
        {
            string stat = File.ReadAllText($"/proc/{pid}/stat");
            int close = stat.LastIndexOf(')');
            if (close < 0) return 0;
            string[] fields = stat[(close + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 1 && int.TryParse(fields[1], out int ppid) ? ppid : 0;
        }
        catch { return 0; }
    }

    private static string LinuxNameOf(int pid)
    {
        try { return File.ReadAllText($"/proc/{pid}/comm").Trim(); }
        catch { return ""; }
    }

    private static int PsValue(int pid, string format)
        => int.TryParse(PsText(pid, format), out int value) ? value : 0;

    private static string PsText(int pid, string format)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "ps",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(format);
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add(pid.ToString());
            using Process? ps = Process.Start(psi);
            if (ps is null) return "";
            string text = ps.StandardOutput.ReadToEnd().Trim();
            ps.WaitForExit(2000);
            return text;
        }
        catch { return ""; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    /// <summary>
    /// Windows Tool Help process record with the native field order and string layout.
    /// Field names and types must match the Win32 structure for P/Invoke enumeration.
    /// </summary>
    private struct PROCESSENTRY32W
    {
        /// <summary>
        /// Size of this structure in bytes, initialized before the first snapshot read.
        /// </summary>
        public uint dwSize;
        /// <summary>
        /// Legacy process-use count returned by the native API.
        /// </summary>
        public uint cntUsage;
        /// <summary>
        /// Process identifier of this snapshot row.
        /// </summary>
        public uint th32ProcessID;
        /// <summary>
        /// Default heap identifier, retained to preserve native structure layout.
        /// </summary>
        public IntPtr th32DefaultHeapID;
        /// <summary>
        /// Module identifier, retained to preserve native structure layout.
        /// </summary>
        public uint th32ModuleID;
        /// <summary>
        /// Thread count reported for the process.
        /// </summary>
        public uint cntThreads;
        /// <summary>
        /// Parent process identifier used by the ancestry walk.
        /// </summary>
        public uint th32ParentProcessID;
        /// <summary>
        /// Base priority reported by the native process snapshot.
        /// </summary>
        public int pcPriClassBase;
        /// <summary>
        /// Native process flags, retained to preserve structure layout.
        /// </summary>
        public uint dwFlags;
        /// <summary>
        /// Null-terminated executable name stored in the fixed native buffer.
        /// </summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
