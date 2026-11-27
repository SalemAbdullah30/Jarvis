using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Jarvis.Core.Mcp;
using static Jarvis.App.Native;

namespace Jarvis.App.Tools;

/// <summary>
/// One MCP server JARVIS started: a hidden child process (no window, no focus) in a job object, so
/// it closes with JARVIS even after a crash. Requests go to its stdin one JSON line each; answers are
/// matched to their request by id. Its stderr is kept out of the log except a short first line.
/// </summary>
internal sealed class McpClient : IDisposable
{
    private readonly string _name;
    private readonly Action<string> _log;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<McpMessage.Response>> _waiting = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private Process? _process;
    private long _nextId;
    private int _stderrLines;

    public McpClient(string name, Action<string> log)
    {
        _name = name;
        _log = log;
    }

    public string Name => _name;
    public bool Running => _process is { HasExited: false };
    public event Action? ToolsChanged;

    public string? Start(McpServerConfig config, IntPtr job)
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
        var launch = McpLaunch.Resolve(config.Command, config.Args, path, File.Exists);
        if (launch is null) return $"\"{config.Command}\" isn't installed or isn't on the PATH.";
        var info = new ProcessStartInfo(launch.Value.Exe, launch.Value.Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = config.Cwd is { Length: > 0 } cwd && Directory.Exists(cwd) ? cwd : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var (key, value) in config.Env) info.Environment[key] = value;
        try
        {
            _process = Process.Start(info);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return ex.Message;
        }
        if (_process is null) return "it didn't start.";
        if (job != IntPtr.Zero) AssignProcessToJobObject(job, _process.Handle);
        _process.StandardInput.AutoFlush = true;
        _process.StandardInput.NewLine = "\n"; // one message per line, the way stdio servers split them
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { Length: > 0 } line && Interlocked.Increment(ref _stderrLines) <= 3)
                _log($"MCP {_name}: {(line.Length > 160 ? line[..160] + "…" : line)}");
        };
        _process.BeginErrorReadLine();
        _process.Exited += (_, _) => FailAll("the server stopped");
        _process.EnableRaisingEvents = true;
        new Thread(ReadLoop) { IsBackground = true, Name = $"MCP {_name}" }.Start();
        return null;
    }

    private void ReadLoop()
    {
        try
        {
            var reader = _process!.StandardOutput;
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                switch (McpProtocol.Parse(line))
                {
                    case McpMessage.Response r:
                        if (_waiting.TryRemove(r.Id, out var done)) done.TrySetResult(r);
                        break;
                    case McpMessage.Request q:
                        // ping is answered; JARVIS offers nothing else (no sampling, no roots, no forms).
                        _ = SendLineAsync(q.Method == "ping" ? McpProtocol.Reply(q.Id, new JsonObject()) : McpProtocol.ReplyError(q.Id, -32601, "JARVIS doesn't support " + q.Method));
                        break;
                    case McpMessage.Notice n when n.Method == "notifications/tools/list_changed":
                        ToolsChanged?.Invoke();
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        FailAll("the server closed its output");
    }

    private void FailAll(string why)
    {
        foreach (var id in _waiting.Keys)
            if (_waiting.TryRemove(id, out var t)) t.TrySetResult(new McpMessage.Response(id, null, why));
    }

    private async Task SendLineAsync(string line)
    {
        if (!Running) return;
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            await _process!.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            _write.Release();
        }
    }

    public async Task<McpMessage.Response> RequestAsync(string method, JsonObject? parameters, TimeSpan timeout, CancellationToken ct)
    {
        if (!Running) return new McpMessage.Response(0, null, "the server isn't running");
        var id = Interlocked.Increment(ref _nextId);
        var done = new TaskCompletionSource<McpMessage.Response>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = done;
        await SendLineAsync(McpProtocol.Request(id, method, parameters)).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        await using (limit.Token.Register(() => done.TrySetResult(new McpMessage.Response(id, null, ct.IsCancellationRequested ? "cancelled" : $"no answer within {timeout.TotalSeconds:0} s"))))
        {
            var answer = await done.Task.ConfigureAwait(false);
            _waiting.TryRemove(id, out _);
            if (answer.Error is not null && answer.Error.StartsWith("no answer", StringComparison.Ordinal))
                _ = SendLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/cancelled", ["params"] = new JsonObject { ["requestId"] = id, ["reason"] = "timeout" } }.ToJsonString());
            return answer;
        }
    }

    public Task NotifyAsync(string method) => SendLineAsync(McpProtocol.Notification(method));

    public void Dispose()
    {
        FailAll("JARVIS is closing");
        try
        {
            if (_process is { HasExited: false })
            {
                _process.StandardInput.Close(); // the polite way to stop a stdio server
                if (!_process.WaitForExit(1500)) _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
        }
        _process?.Dispose();
        _write.Dispose();
    }
}

/// <summary>All the servers in config\mcp.json, started once, with their tools listed.</summary>
internal sealed class McpHost : IDisposable
{
    private readonly Action<string> _log;
    private readonly IntPtr _job = WhisperSidecar.CreateKillOnCloseJob();
    private readonly Dictionary<string, McpClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private List<McpTool> _tools = [];

    public McpHost(Action<string> log) => _log = log;

    public IReadOnlyList<McpTool> Tools { get { lock (_lock) return _tools.ToList(); } }
    public event Action? Changed;

    /// <summary>Starts every enabled server and lists its tools. Servers that fail are logged and skipped.</summary>
    public async Task StartAsync(McpConfig config, string version, CancellationToken ct)
    {
        var found = new List<McpTool>();
        foreach (var (name, server) in config.Servers)
        {
            if (!server.Enabled) continue;
            var client = new McpClient(name, _log);
            var problem = client.Start(server, _job);
            if (problem is not null)
            {
                _log.Invoke($"MCP {name}: not started ({problem})");
                client.Dispose();
                continue;
            }
            var hello = await client.RequestAsync("initialize", McpProtocol.Initialize(version), TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
            if (hello.Error is not null && !client.Running)
            {
                _log.Invoke($"MCP {name}: didn't start ({hello.Error}).");
                client.Dispose();
                continue;
            }
            if (hello.Error is null) await client.NotifyAsync("notifications/initialized").ConfigureAwait(false);
            var tools = await ListAsync(client, ct).ConfigureAwait(false);
            var offered = new List<McpTool>();
            foreach (var t in tools)
            {
                if (McpSafety.Refusal(t, server) is { } why) _log.Invoke($"MCP {name}: leaving out {t.Name} ({why}).");
                else offered.Add(t);
            }
            found.AddRange(offered);
            lock (_lock) _clients[name] = client;
            client.ToolsChanged += () => _ = RefreshAsync(name, server);
            _log.Invoke($"MCP {name}: ready with {offered.Count} tool(s){(offered.Count > 0 ? ": " + string.Join(", ", offered.Take(8).Select(t => t.Name)) + (offered.Count > 8 ? ", …" : "") : "")}.");
        }
        lock (_lock) _tools = found;
        Changed?.Invoke();
    }

    private static async Task<List<McpTool>> ListAsync(McpClient client, CancellationToken ct)
    {
        var all = new List<McpTool>();
        string? cursor = null;
        for (var page = 0; page < 20; page++)
        {
            var r = await client.RequestAsync("tools/list", McpProtocol.ListTools(cursor), TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            if (r.Result is null) break;
            var (tools, next) = McpProtocol.ParseTools(client.Name, r.Result);
            all.AddRange(tools);
            if (next is null) break;
            cursor = next;
        }
        return all;
    }

    private async Task RefreshAsync(string name, McpServerConfig server)
    {
        McpClient? client;
        lock (_lock) _clients.TryGetValue(name, out client);
        if (client is null) return;
        var tools = (await ListAsync(client, CancellationToken.None).ConfigureAwait(false)).Where(t => McpSafety.Refusal(t, server) is null).ToList();
        lock (_lock) _tools = _tools.Where(t => !t.Server.Equals(name, StringComparison.OrdinalIgnoreCase)).Concat(tools).ToList();
        _log.Invoke($"MCP {name}: its tools changed; now {tools.Count}.");
        Changed?.Invoke();
    }

    public async Task<(bool Ok, string Text)> CallAsync(McpTool tool, JsonObject arguments, CancellationToken ct)
    {
        McpClient? client;
        lock (_lock) _clients.TryGetValue(tool.Server, out client);
        if (client is null || !client.Running) return (false, $"The {tool.Server} server isn't running.");
        var r = await client.RequestAsync("tools/call", McpProtocol.CallTool(tool.Name, arguments), TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);
        if (r.Result is null) return (false, $"{tool.Server} didn't do it: {r.Error ?? "no answer"}.");
        var (isError, text) = McpProtocol.ParseCallResult(r.Result);
        return (!isError, text);
    }

    public string Status()
    {
        lock (_lock)
            return _clients.Count == 0 ? "No MCP servers are running." :
                string.Join("; ", _clients.Values.Select(c => $"{c.Name} {(c.Running ? "running" : "stopped")}, {_tools.Count(t => t.Server.Equals(c.Name, StringComparison.OrdinalIgnoreCase))} tools"));
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var c in _clients.Values) c.Dispose();
            _clients.Clear();
        }
    }
}
