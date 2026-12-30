using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orchestrator.Core.Tools;

public class McpException(string m) : Exception(m);

/// <param name="ReadOnly">The server declares that the tool changes nothing.</param>
/// <param name="Destructive">The server declares that the tool can destroy something.</param>
public record McpTool(string Name, string Description, JsonElement Schema, bool ReadOnly, bool Destructive = false);

/// <summary>Talks to one MCP server, either a program (stdio) or an address (streamable HTTP).</summary>
public abstract class McpClient : IAsyncDisposable
{
    protected const string Version = "2025-06-18";
    int _next;
    public abstract bool Alive { get; }
    protected abstract Task<JsonElement> SendAsync(int? id, JsonObject message, TimeSpan timeout, CancellationToken ct);
    public abstract ValueTask DisposeAsync();

    protected async Task<JsonElement> CallAsync(string method, JsonNode args, TimeSpan timeout, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _next);
        return await SendAsync(id, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args }, timeout, ct);
    }

    protected async Task HelloAsync(CancellationToken ct)
    {
        await CallAsync("initialize", new JsonObject
        {
            ["protocolVersion"] = Version, ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "multi-agent-orchestrator", ["version"] = "1.0" },
        }, TimeSpan.FromSeconds(60), ct);
        await SendAsync(null, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }, TimeSpan.FromSeconds(20), ct);
    }

    public async Task<List<McpTool>> ToolsAsync(CancellationToken ct)
    {
        var list = new List<McpTool>();
        string? cursor = null;
        do
        {
            var r = await CallAsync("tools/list", cursor is null ? new JsonObject() : new JsonObject { ["cursor"] = cursor }, TimeSpan.FromSeconds(60), ct);
            foreach (var t in r.Obj("tools")?.EnumerateArray().ToList() ?? [])
                if (t.Str("name") is { } name)
                    list.Add(new(name, t.Str("description") ?? "", t.Obj("inputSchema") ?? JsonSerializer.SerializeToElement(new { type = "object" }), t.Obj("annotations")?.Bool("readOnlyHint") == true, t.Obj("annotations")?.Bool("destructiveHint") == true));
            cursor = r.Str("nextCursor");
        } while (cursor != null && list.Count < 2000);
        return list;
    }

    /// <summary>Returns the server's result object as it is: "content", and "isError" when the tool failed.</summary>
    public Task<JsonElement> CallToolAsync(string name, JsonElement args, CancellationToken ct) =>
        CallAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args.ValueKind == JsonValueKind.Object ? JsonObject.Create(args) : new JsonObject() }, TimeSpan.FromMinutes(30), ct);

    protected static JsonElement Result(JsonElement e) => e.Obj("error") is { } err
        ? throw new McpException(err.Str("message") ?? I18n.T("Sunucu hata bildirdi."))
        : e.TryGetProperty("result", out var r) ? r.Clone() : default;
}

public sealed class McpProgram : McpClient
{
    readonly Process _p;
    readonly Dictionary<int, TaskCompletionSource<JsonElement>> _calls = [];
    readonly object _gate = new();
    string _lastError = "";
    bool _closed;
    public override bool Alive => !_closed;

    McpProgram(Process p)
    {
        _p = p;
        _ = Task.Run(async () => { while (await p.StandardError.ReadLineAsync() is { } l) if (l.Trim().Length > 0) _lastError = l; });
        _ = Task.Run(ReadAsync);
    }

    public static async Task<McpProgram> StartAsync(string command, IEnumerable<string> args, string cwd, IDictionary<string, string>? env, CancellationToken ct)
    {
        McpProgram c;
        // Without this, Python on Windows garbles every letter outside the PC's old code page.
        env = new Dictionary<string, string>(env ?? new Dictionary<string, string>()) { ["PYTHONUTF8"] = "1" };
        try { c = new(Processes.Start(Processes.Info(Resolve(command, cwd), args, cwd, env))); }
        catch (System.ComponentModel.Win32Exception e) { throw new McpException(I18n.T("{0} başlatılamadı: {1}", command, e.Message)); }
        try { await c.HelloAsync(ct); return c; }
        catch { await c.DisposeAsync(); throw; }
    }

    /// <summary>Finds the program like a terminal would. CreateProcess alone does not see "npx.cmd" when asked for "npx".</summary>
    public static string Resolve(string command, string cwd)
    {
        if (Path.IsPathFullyQualified(command)) return command;
        var dirs = command.IndexOfAny(['\\', '/']) >= 0 || command.StartsWith('.') ? [cwd]
            : new[] { cwd }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var d in dirs.Where(Path.IsPathFullyQualified))
            foreach (var ext in Path.HasExtension(command) ? new[] { "" } : [".exe", ".cmd", ".bat"])
                if (File.Exists(Path.Combine(d, command + ext))) return Path.GetFullPath(Path.Combine(d, command + ext));
        throw new McpException(I18n.T("{0} bu bilgisayarda bulunamadı.", command));
    }

    async Task ReadAsync()
    {
        try
        {
            while (await _p.StandardOutput.ReadLineAsync() is { } line)
            {
                JsonElement e;
                try { using var d = JsonDocument.Parse(line); e = d.RootElement.Clone(); } catch (JsonException) { continue; }
                if (e.ValueKind != JsonValueKind.Object) continue;
                if (e.Str("method") is { } method)
                {
                    if (!e.TryGetProperty("id", out var id)) continue;
                    Write(method == "ping" ? new { jsonrpc = "2.0", id, result = new { } } : (object)new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Not supported" } });
                }
                else if (e.Num("id") is { } n)
                {
                    TaskCompletionSource<JsonElement>? tcs;
                    lock (_gate) _calls.Remove((int)n, out tcs);
                    tcs?.TrySetResult(e);
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        List<TaskCompletionSource<JsonElement>> open;
        lock (_gate) { _closed = true; open = [.. _calls.Values]; _calls.Clear(); }
        await Task.Delay(100); // The reason usually arrives on stderr at the same moment.
        foreach (var t in open) t.TrySetException(new McpException(I18n.T("Sunucu kapandı.") + " " + ActivityFeed.Trim(_lastError, 400)));
    }

    void Write(object o)
    {
        lock (_gate) try { _p.StandardInput.WriteLine(Json.Write(o)); _p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    protected override async Task<JsonElement> SendAsync(int? id, JsonObject message, TimeSpan timeout, CancellationToken ct)
    {
        if (id is not { } n) { Write(message); return default; }
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) { if (_closed) throw new McpException(I18n.T("Sunucu kapalı.") + " " + ActivityFeed.Trim(_lastError, 400)); _calls[n] = tcs; }
        Write(message);
        try { return Result(await tcs.Task.WaitAsync(timeout, ct)); }
        catch (TimeoutException) { throw new McpException(I18n.T("Sunucu zamanında yanıt vermedi.") + " " + ActivityFeed.Trim(_lastError, 400)); }
        finally { lock (_gate) _calls.Remove(n); }
    }

    public override ValueTask DisposeAsync() { _closed = true; Processes.Kill(_p); return ValueTask.CompletedTask; }
}

public sealed class McpAddress : McpClient
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
    readonly string _url;
    readonly IDictionary<string, string> _headers;
    string? _session;
    public override bool Alive => true;

    McpAddress(string url, IDictionary<string, string> headers) => (_url, _headers) = (url, headers);

    public static async Task<McpAddress> StartAsync(string url, IDictionary<string, string> headers, CancellationToken ct)
    {
        var c = new McpAddress(url, headers);
        await c.HelloAsync(ct);
        return c;
    }

    protected override async Task<JsonElement> SendAsync(int? id, JsonObject message, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var q = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
            q.Headers.Accept.Add(new("application/json"));
            q.Headers.Accept.Add(new("text/event-stream"));
            q.Headers.TryAddWithoutValidation("MCP-Protocol-Version", Version);
            if (_session != null) q.Headers.TryAddWithoutValidation("Mcp-Session-Id", _session);
            foreach (var (k, v) in _headers) q.Headers.TryAddWithoutValidation(k, v);
            using var r = await Http.SendAsync(q, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if ((int)r.StatusCode is 401 or 403) throw new McpException(I18n.T("Sunucu giriş istiyor. Erişim anahtarı eksik ya da geçersiz."));
            if (!r.IsSuccessStatusCode) throw new McpException(I18n.T("Sunucu isteği kabul etmedi ({0}).", (int)r.StatusCode));
            if (r.Headers.TryGetValues("Mcp-Session-Id", out var s)) _session = s.First();
            if (id is null) return default;
            using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(cts.Token));
            if (r.Content.Headers.ContentType?.MediaType != "text/event-stream")
            {
                using var d = JsonDocument.Parse(await reader.ReadToEndAsync(cts.Token));
                return Result(d.RootElement);
            }
            var data = new StringBuilder();
            while (await reader.ReadLineAsync(cts.Token) is { } line)
            {
                if (line.StartsWith("data:")) { data.Append(line.AsSpan(5)).Append('\n'); continue; }
                if (line.Length > 0 || data.Length == 0) continue;
                using var d = JsonDocument.Parse(data.ToString());
                data.Clear();
                if (d.RootElement.Num("id") == id && d.RootElement.Str("method") is null) return Result(d.RootElement);
            }
            throw new McpException(I18n.T("Sunucu yanıt vermeden bağlantıyı kapattı."));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new McpException(I18n.T("Sunucu zamanında yanıt vermedi.")); }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or UriFormatException) { throw new McpException(I18n.T("Sunucuya ulaşılamadı:") + " " + e.Message); }
    }

    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
