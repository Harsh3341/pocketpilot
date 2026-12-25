using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PocketPilot.Core;

namespace PocketPilot.Providers.Codex;

/// <summary>
/// JSON-RPC client for a child codex app-server process.
/// </summary>
public sealed class CodexRpcClient(AppConfig config) : IAsyncDisposable
{
    private Process? _process;
    private StreamWriter? _stdin;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private int _nextId;
    private Task? _readLoop;
    /// <summary>
    /// Gets, sets, or exposes the set member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Func<string, JsonElement, Task<JsonElement?>>? ServerRequestHandler { get; set; }
    /// <summary>
    /// Gets, sets, or exposes the set member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Action<string, JsonElement>? NotificationHandler { get; set; }
    /// <summary>
    /// Gets, sets, or exposes the Exited member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public event Action? Exited;
    /// <summary>
    /// Performs the StartAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ProcessStartInfo psi = new ProcessStartInfo
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        string bin = config.CodexBin;
        if (OperatingSystem.IsWindows() && !bin.Contains(Path.DirectorySeparatorChar) && !bin.Contains('/') &&
            string.IsNullOrEmpty(Path.GetExtension(bin)))
        {
            psi.FileName = "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add($"{bin} app-server");
        }
        else
        {
            psi.FileName = bin;
            psi.ArgumentList.Add("app-server");
        }

        _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _process.Exited += (_, _) =>
        {
            FailAll(new InvalidOperationException("Codex app-server exited."));
            Exited?.Invoke();
        };

        if (!_process.Start())
            throw new InvalidOperationException("Could not start Codex app-server.");

        _stdin = _process.StandardInput;

        _ = Task.Run(async () =>
        {
            try
            {
                while (await _process.StandardError.ReadLineAsync() is { } line)
                    Log.Debug($"codex stderr: {line}");
            }
            catch { /* process ended */ }
        });

        _readLoop = Task.Run(ReadLoopAsync);

        JsonElement init = await RequestAsync("initialize", new
        {
            clientInfo = new
            {
                name = "pocketpilot",
                title = "PocketPilot",
                version = "0.2.0",
            },
        }, TimeSpan.FromSeconds(30), ct);

        SendNotification("initialized", new { });
        Log.Debug($"codex initialized: {init}");
    }
    /// <summary>
    /// Performs the RequestAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task<JsonElement> RequestAsync(
        string method, object? @params, TimeSpan timeout, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        string key = id.ToString();
        TaskCompletionSource<JsonElement> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[key] = tcs;

        SendRaw(new Dictionary<string, object?>
        {
            ["method"] = method,
            ["id"] = id,
            ["params"] = @params,
        });

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        using CancellationTokenRegistration reg = timeoutCts.Token.Register(() =>
        {
            if (_pending.TryRemove(key, out TaskCompletionSource<JsonElement>? pending))
                pending.TrySetException(new TimeoutException($"Codex {method} timed out."));
        });

        return await tcs.Task;
    }
    /// <summary>
    /// Performs the SendNotification operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void SendNotification(string method, object? @params)
        => SendRaw(new Dictionary<string, object?> { ["method"] = method, ["params"] = @params });

    private void SendRaw(object message)
    {
        string json = JsonSerializer.Serialize(message);
        lock (_writeLock)
        {
            if (_stdin is null) throw new InvalidOperationException("Codex app-server is not running.");
            _stdin.WriteLine(json);
            _stdin.Flush();
        }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            StreamReader stdout = _process!.StandardOutput;
            while (await stdout.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(line);
                    await HandleMessageAsync(doc.RootElement.Clone());
                }
                catch (Exception ex)
                {
                    Log.Error($"Codex message handling failed: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"codex stdout loop ended: {ex.Message}");
        }
    }

    private async Task HandleMessageAsync(JsonElement root)
    {
        bool hasId = root.TryGetProperty("id", out JsonElement idElement);
        bool hasMethod = root.TryGetProperty("method", out JsonElement methodElement);
        string method = hasMethod ? methodElement.GetString() ?? "" : "";

        if (hasId && !hasMethod)
        {
            string key = IdKey(idElement);
            if (_pending.TryRemove(key, out TaskCompletionSource<JsonElement>? tcs))
            {
                if (root.TryGetProperty("error", out JsonElement error))
                {
                    string? message = error.TryGetProperty("message", out JsonElement m) ? m.GetString() : "Codex request failed";
                    tcs.TrySetException(new InvalidOperationException(message));
                }
                else if (root.TryGetProperty("result", out JsonElement result))
                {
                    tcs.TrySetResult(result.Clone());
                }
                else
                {
                    tcs.TrySetResult(default);
                }
            }
            return;
        }

        if (hasId && hasMethod)
        {
            JsonElement @params = root.TryGetProperty("params", out JsonElement p) ? p.Clone() : default;
            JsonElement? result = null;
            try
            {
                if (ServerRequestHandler is not null)
                    result = await ServerRequestHandler(method, @params);
            }
            catch (Exception ex)
            {
                Log.Error($"Codex server request {method} failed: {ex.Message}");
            }

            if (result is null)
            {
                SendRaw(new Dictionary<string, object?>
                {
                    ["id"] = idElement.Clone(),
                    ["error"] = new { code = -32601, message = "Not supported by PocketPilot" },
                });
            }
            else
            {
                SendRaw(new Dictionary<string, object?>
                {
                    ["id"] = idElement.Clone(),
                    ["result"] = result.Value,
                });
            }
            return;
        }

        if (hasMethod && NotificationHandler is not null)
        {
            JsonElement @params = root.TryGetProperty("params", out JsonElement p) ? p.Clone() : default;
            NotificationHandler(method, @params);
        }
    }

    private static string IdKey(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => id.GetString() ?? "",
        JsonValueKind.Number => id.GetRawText(),
        _ => id.GetRawText(),
    };

    private void FailAll(Exception error)
    {
        foreach (string key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out TaskCompletionSource<JsonElement>? tcs))
                tcs.TrySetException(error);
        }
    }
    /// <summary>
    /// Performs the DisposeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Process? process = _process;
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
        catch { /* already gone */ }
        process.Dispose();
        _process = null;
        _stdin = null;
        FailAll(new ObjectDisposedException(nameof(CodexRpcClient)));
    }
}
