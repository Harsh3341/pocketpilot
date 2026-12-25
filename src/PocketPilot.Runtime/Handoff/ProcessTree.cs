using System.Diagnostics;
using System.Runtime.InteropServices;
using PocketPilot.Core;

namespace PocketPilot.Runtime.Handoff;

/// <summary>
/// Walks parent processes to find the agent that started a command.
/// </summary>
public static class ProcessTree
{
    private static readonly string[] AgentNames = { "claude", "codex" };
    /// <summary>
    /// Performs the FindAgentAncestor operation.
    /// It exposes this behavior to callers of the containing type.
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
        /// Gets, sets, or exposes the Pid member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public int Pid;
        /// <summary>
        /// Gets, sets, or exposes the ParentPid member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public int ParentPid;
        /// <summary>
        /// Gets, sets, or exposes the Name member value.
        /// Callers use this member to access the containing type state.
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
    private struct PROCESSENTRY32W
    {
        /// <summary>
        /// Gets, sets, or exposes the dwSize member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public uint dwSize;
        /// <summary>
        /// Gets, sets, or exposes the cntUsage member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public uint cntUsage;
        /// <summary>
        /// Gets, sets, or exposes the th32ProcessID member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public uint th32ProcessID;
        /// <summary>
        /// Gets, sets, or exposes the th32DefaultHeapID member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public IntPtr th32DefaultHeapID;
        /// <summary>
        /// Gets, sets, or exposes the th32ModuleID member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public uint th32ModuleID;
        /// <summary>
        /// Gets, sets, or exposes the cntThreads member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public uint cntThreads;
        /// <summary>
        /// Gets, sets, or exposes the th32ParentProcessID member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public uint th32ParentProcessID;
        /// <summary>
        /// Gets, sets, or exposes the pcPriClassBase member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public int pcPriClassBase;
        /// <summary>
        /// Gets, sets, or exposes the dwFlags member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public uint dwFlags;
        /// <summary>
        /// Gets, sets, or exposes the szExeFile member value.
        /// Callers use this member to access the containing type state.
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
