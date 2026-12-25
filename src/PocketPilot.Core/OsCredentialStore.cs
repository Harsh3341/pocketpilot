using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace PocketPilot.Core;

/// <summary>
/// Cross-platform OS-backed credential store for messaging tokens and remote-control settings.
/// - Windows: DPAPI (CryptProtectData / CryptUnprotectData, CurrentUser scope)
/// - macOS: Keychain via /usr/bin/security (with 0600 file fallback)
/// - Linux: 0600 user-private store under ~/.config/pocketpilot/
/// </summary>
public sealed class OsCredentialStore
{
    /// <summary>
    /// Gets, sets, or exposes the KnownKeys member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public static readonly IReadOnlyList<string> KnownKeys =
    [
        "TELEGRAM_BOT_TOKEN",
        "TELEGRAM_ALLOWED_CHAT_ID",
        "TELEGRAM_ALLOWED_USER_ID",
        "DISCORD_BOT_TOKEN",
        "DISCORD_ALLOWED_CHANNEL_ID",
        "DISCORD_ALLOWED_USER_ID",
        "SLACK_BOT_TOKEN",
        "SLACK_APP_TOKEN",
        "SLACK_ALLOWED_CHANNEL_ID",
        "SLACK_ALLOWED_USER_ID",
    ];

    private const string MacServiceName = "PocketPilot";
    private readonly string _filePath;
    private readonly object _lock = new();
    /// <summary>
    /// Gets, sets, or exposes the BackendName member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string BackendName => OperatingSystem.IsWindows()
        ? "Windows DPAPI (CurrentUser)"
        : OperatingSystem.IsMacOS()
            ? "macOS Keychain"
            : "Linux Private Store (0600)";
    /// <summary>
    /// Gets, sets, or exposes the customFilePath member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public OsCredentialStore(string? customFilePath = null)
    {
        _filePath = customFilePath ?? DefaultStorePath();
    }
    /// <summary>
    /// Performs the DefaultStorePath operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public static string DefaultStorePath()
    {
        if (OperatingSystem.IsWindows())
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "PocketPilot", "credentials.dat");
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "pocketpilot", "credentials.json");
    }
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public string? Get(string key)
    {
        string normalized = NormalizeKey(key);
        lock (_lock)
        {
            if (OperatingSystem.IsMacOS() && _filePath == DefaultStorePath())
            {
                string? kc = TryMacKeychainGet(normalized);
                if (kc is not null) return kc;
            }

            Dictionary<string, string> map = LoadAllUnlocked();
            return map.TryGetValue(normalized, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : null;
        }
    }
    /// <summary>
    /// Performs the Set operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Set(string key, string value)
    {
        string normalized = NormalizeKey(key);
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Credential value cannot be empty.", nameof(value));

        lock (_lock)
        {
            if (OperatingSystem.IsMacOS() && _filePath == DefaultStorePath())
            {
                if (TryMacKeychainSet(normalized, value.Trim()))
                    return;
            }

            Dictionary<string, string> map = LoadAllUnlocked();
            map[normalized] = value.Trim();
            SaveAllUnlocked(map);
        }
    }
    /// <summary>
    /// Performs the Delete operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public bool Delete(string key)
    {
        string normalized = NormalizeKey(key);
        lock (_lock)
        {
            if (OperatingSystem.IsMacOS() && _filePath == DefaultStorePath())
            {
                TryMacKeychainDelete(normalized);
            }

            Dictionary<string, string> map = LoadAllUnlocked();
            bool removed = map.Remove(normalized);
            if (removed)
                SaveAllUnlocked(map);
            return removed;
        }
    }
    /// <summary>
    /// Performs the ListKeys operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public IReadOnlyList<string> ListKeys()
    {
        lock (_lock)
        {
            HashSet<string> keys = new(LoadAllUnlocked().Keys, StringComparer.OrdinalIgnoreCase);
            if (OperatingSystem.IsMacOS() && _filePath == DefaultStorePath())
            {
                foreach (string known in KnownKeys)
                {
                    if (TryMacKeychainGet(known) is not null)
                        keys.Add(known);
                }
            }
            return keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private Dictionary<string, string> LoadAllUnlocked()
    {
        if (!File.Exists(_filePath))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            byte[] raw = File.ReadAllBytes(_filePath);
            if (raw.Length == 0)
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            byte[] plain = OperatingSystem.IsWindows() ? WindowsDpapi.Unprotect(raw) : raw;
            string json = Encoding.UTF8.GetString(plain);
            Dictionary<string, string>? parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            return parsed is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveAllUnlocked(Dictionary<string, string> map)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(map));
        byte[] toWrite = OperatingSystem.IsWindows() ? WindowsDpapi.Protect(plain) : plain;
        File.WriteAllBytes(_filePath, toWrite);

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(_filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { }
        }
    }

    private static string NormalizeKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Credential key is required.", nameof(key));
        return key.Trim().ToUpperInvariant();
    }

    private static string? TryMacKeychainGet(string key)
    {
        (int code, string stdout) = RunProcess("/usr/bin/security", ["find-generic-password", "-s", MacServiceName, "-a", key, "-w"]);
        return code == 0 && !string.IsNullOrWhiteSpace(stdout) ? stdout.Trim() : null;
    }

    private static bool TryMacKeychainSet(string key, string value)
    {
        (int code, _) = RunProcess("/usr/bin/security", ["add-generic-password", "-U", "-s", MacServiceName, "-a", key, "-w", value]);
        return code == 0;
    }

    private static void TryMacKeychainDelete(string key)
    {
        RunProcess("/usr/bin/security", ["delete-generic-password", "-s", MacServiceName, "-a", key]);
    }

    private static (int ExitCode, string Stdout) RunProcess(string fileName, string[] args)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using Process? p = Process.Start(psi);
            if (p is null) return (-1, "");
            string stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return (p.ExitCode, stdout);
        }
        catch
        {
            return (-1, "");
        }
    }

    [SupportedOSPlatform("windows")]
    private static class WindowsDpapi
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct DataBlob
        {
            /// <summary>
            /// Gets, sets, or exposes the cbData member value.
            /// Callers use this member to access the containing type state.
            /// </summary>
            public int cbData;
            /// <summary>
            /// Gets, sets, or exposes the pbData member value.
            /// Callers use this member to access the containing type state.
            /// </summary>
            public nint pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(
            ref DataBlob pDataIn,
            string? szDataDescr,
            nint pOptionalEntropy,
            nint pvReserved,
            nint pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(
            ref DataBlob pDataIn,
            nint ppszDataDescr,
            nint pOptionalEntropy,
            nint pvReserved,
            nint pPromptStruct,
            int dwFlags,
            out DataBlob pDataOut);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint LocalFree(nint hMem);
        /// <summary>
        /// Provides the documented public member of this PocketPilot type.
        /// Callers use it as part of the application API.
        /// </summary>
        public static byte[] Protect(byte[] plain)
        {
            DataBlob input = AllocBlob(plain);
            DataBlob output = default;
            try
            {
                if (!CryptProtectData(ref input, "PocketPilot", nint.Zero, nint.Zero, nint.Zero, 0, out output))
                    throw new InvalidOperationException($"DPAPI CryptProtectData failed (Win32 error {Marshal.GetLastWin32Error()}).");
                return CopyAndFree(output);
            }
            finally
            {
                if (input.pbData != nint.Zero) Marshal.FreeHGlobal(input.pbData);
            }
        }
        /// <summary>
        /// Provides the documented public member of this PocketPilot type.
        /// Callers use it as part of the application API.
        /// </summary>
        public static byte[] Unprotect(byte[] cipher)
        {
            DataBlob input = AllocBlob(cipher);
            DataBlob output = default;
            try
            {
                if (!CryptUnprotectData(ref input, nint.Zero, nint.Zero, nint.Zero, nint.Zero, 0, out output))
                    throw new InvalidOperationException($"DPAPI CryptUnprotectData failed (Win32 error {Marshal.GetLastWin32Error()}).");
                return CopyAndFree(output);
            }
            finally
            {
                if (input.pbData != nint.Zero) Marshal.FreeHGlobal(input.pbData);
            }
        }

        private static DataBlob AllocBlob(byte[] bytes)
        {
            nint ptr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return new DataBlob { cbData = bytes.Length, pbData = ptr };
        }

        private static byte[] CopyAndFree(DataBlob blob)
        {
            try
            {
                byte[] result = new byte[blob.cbData];
                if (blob.cbData > 0 && blob.pbData != nint.Zero)
                    Marshal.Copy(blob.pbData, result, 0, blob.cbData);
                return result;
            }
            finally
            {
                if (blob.pbData != nint.Zero) LocalFree(blob.pbData);
            }
        }
    }
}
