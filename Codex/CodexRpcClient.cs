using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PocketPilot.Codex;

/// <summary>JSON-RPC client for a child codex app-server process.</summary>
public sealed class CodexRpcClient : IAsyncDisposable
{
    private readonly AppConfig _config;
    private Process? _process;
    private StreamWriter? _stdin;
    private readonly object _writeLock = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private int _nextId;
    private Task? _readLoop;

    public Func<string, JsonElement, Task<JsonElement?>>? ServerRequestHandler { get; set; }
    public Action<string, JsonElement>? NotificationHandler { get; set; }
    public event Action? Exited;

    public CodexRpcClient(AppConfig config) => _config = config;

    /// <summary>Starts app-server and performs the initialize handshake.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ProcessStartInfo psi = new ProcessStartInfo
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        string bin = _config.CodexBin;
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
            catch (Exception) { /* process ended */ }
        });

        _readLoop = Task.Run(ReadLoopAsync);

        JsonElement init = await RequestAsync("initialize", new
        {
            clientInfo = new
            {
                name = "pocketpilot",
                title = "PocketPilot",
                version = "0.1.0",
            },
        }, TimeSpan.FromSeconds(30), ct);

        SendNotification("initialized", new { });
        Log.Debug($"codex initialized: {init}");
    }

    /// <summary>Sends a request and waits for its response.</summary>
    public async Task<JsonElement> RequestAsync(
        string method, object? @params, TimeSpan timeout, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        string key = id.ToString();
        TaskCompletionSource<JsonElement> tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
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

    /// <summary>Sends a one-way JSON-RPC notification.</summary>
    public void SendNotification(string method, object? @params)
        => SendRaw(new Dictionary<string, object?> { ["method"] = method, ["params"] = @params });

    /// <summary>Writes one JSON message to app-server.</summary>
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

    /// <summary>Reads and dispatches messages from app-server.</summary>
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

    /// <summary>Handles responses, server requests and notifications.</summary>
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

    /// <summary>Normalizes a JSON-RPC id into a dictionary key.</summary>
    private static string IdKey(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => id.GetString() ?? "",
        JsonValueKind.Number => id.GetRawText(),
        _ => id.GetRawText(),
    };

    /// <summary>Fails all waiting requests when the process exits.</summary>
    private void FailAll(Exception error)
    {
        foreach (string key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out TaskCompletionSource<JsonElement>? tcs))
                tcs.TrySetException(error);
        }
    }

    /// <summary>Kills app-server and releases resources.</summary>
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
        catch (Exception) { /* already gone */ }
        process.Dispose();
        _process = null;
        _stdin = null;
        FailAll(new ObjectDisposedException(nameof(CodexRpcClient)));
    }
}
