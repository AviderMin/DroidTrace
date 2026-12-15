using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DroidTrace.App.WinUI.Services;

/// <summary>Agent Bridge 安全拒绝异常（映射为明确的 HTTP 403 / 423 状态码，客户端不得绕过）。</summary>
public sealed class AgentPolicyDeniedException : Exception
{
    public int HttpStatusCode { get; }

    public AgentPolicyDeniedException(string message, int httpStatusCode = 403)
        : base(message)
    {
        HttpStatusCode = httpStatusCode;
    }
}

/// <summary>
/// 轻量本机 Agent 介入桥（127.0.0.1 临时端口 + 随机 Token）：
/// 将正在运行的桌面端实时投屏（scrcpy control socket + GPU 最新帧）、目标机绑定、受控 ADB Shell
/// 与审计记录暴露给本地 <c>droidtrace</c> CLI / MCP Server，并与桌面 UI 实时联动。
/// </summary>
public sealed class AgentControlBridge : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly WorkspaceService _workspace;
    private readonly string _descriptorPath;
    private readonly string _token;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptTask;

    public AgentControlBridge(WorkspaceService workspace, string workRoot)
    {
        _workspace = workspace;
        _descriptorPath = Path.Combine(workRoot, "agent-bridge.json");
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        WriteDescriptor();
        _acceptTask = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }
    public string DescriptorPath => _descriptorPath;

    private void WriteDescriptor()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_descriptorPath)!);
            var json = JsonSerializer.Serialize(new
            {
                port = Port,
                pid = Environment.ProcessId,
                token = _token,
                startedAt = DateTimeOffset.UtcNow,
            }, JsonOpts);
            File.WriteAllText(_descriptorPath, json, Encoding.UTF8);
        }
        catch { /* 写入失败不影响桌面端启动 */ }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 65_000;
                client.SendTimeout = 65_000;
                using var stream = client.GetStream();

                var req = await ReadHttpRequestAsync(stream, _cts.Token).ConfigureAwait(false);
                if (req is null)
                    return;

                if (!req.Headers.TryGetValue("x-droidtrace-token", out var tok)
                    || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(tok), Encoding.UTF8.GetBytes(_token)))
                {
                    await WriteJsonAsync(stream, 401, new { error = "Unauthorized" }).ConfigureAwait(false);
                    return;
                }

                await DispatchAsync(stream, req, _cts.Token).ConfigureAwait(false);
            }
            catch
            {
                // 客户端断开或超时忽略
            }
        }
    }

    private async Task DispatchAsync(NetworkStream stream, HttpReq req, CancellationToken ct)
    {
        try
        {
            var path = req.Path;
            var device = req.Query.TryGetValue("device", out var dv) ? dv : null;

            if (req.Method == "GET" && path == "/status")
            {
                var status = _workspace.GetAgentMirrorStatus(device);
                await WriteJsonAsync(stream, 200, status).ConfigureAwait(false);
                return;
            }

            if (req.Method == "GET" && path == "/screen")
            {
                var frame = await _workspace.CaptureAgentScreenAsync(device, ct).ConfigureAwait(false);
                if (frame is null)
                {
                    await WriteJsonAsync(stream, 404, new { error = "未找到可用在线设备或画面尚未就绪。" }).ConfigureAwait(false);
                    return;
                }
                await WriteBytesAsync(
                    stream,
                    200,
                    "image/png",
                    frame.Png,
                    new Dictionary<string, string>
                    {
                        ["X-Screen-Width"] = frame.Width.ToString(),
                        ["X-Screen-Height"] = frame.Height.ToString(),
                        ["X-Transport-Id"] = frame.TransportId.ToString(),
                        ["X-Device-Serial"] = frame.Serial,
                        ["X-Source"] = frame.Source,
                    }).ConfigureAwait(false);
                return;
            }

            if (req.Method == "GET" && path == "/ui-tree")
            {
                var tree = await _workspace.DumpUiTreeAsync(device, ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, 200, tree).ConfigureAwait(false);
                return;
            }

            if (req.Method == "POST" && path == "/select-device")
            {
                var body = JsonSerializer.Deserialize<AgentSelectDeviceRequest>(req.Body, JsonOpts);
                if (body is null || string.IsNullOrWhiteSpace(body.Device))
                {
                    await WriteJsonAsync(stream, 400, new { error = "请求体缺少 device 参数（transport_id 或序列号）。" }).ConfigureAwait(false);
                    return;
                }

                var result = _workspace.SelectAgentTargetFromBridge(body.Device);
                await WriteJsonAsync(stream, 200, result).ConfigureAwait(false);
                return;
            }

            if (req.Method == "POST" && path == "/action")
            {
                var body = JsonSerializer.Deserialize<AgentActionRequest>(req.Body, JsonOpts);
                if (body is null || string.IsNullOrWhiteSpace(body.Action))
                {
                    await WriteJsonAsync(stream, 400, new { error = "请求体缺少 action 字段。" }).ConfigureAwait(false);
                    return;
                }

                var result = await _workspace.ExecuteAgentActionAsync(body, ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, 200, result).ConfigureAwait(false);
                return;
            }

            if (req.Method == "POST" && path == "/shell")
            {
                var body = JsonSerializer.Deserialize<AgentShellRequest>(req.Body, JsonOpts);
                if (body is null || string.IsNullOrWhiteSpace(body.Command))
                {
                    await WriteJsonAsync(stream, 400, new { error = "请求体缺少 command 字段。" }).ConfigureAwait(false);
                    return;
                }

                var result = await _workspace.ExecuteAgentShellAsync(body, ct).ConfigureAwait(false);
                await WriteJsonAsync(stream, 200, result).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(stream, 404, new { error = $"Unknown endpoint: {req.Method} {path}" }).ConfigureAwait(false);
        }
        catch (AgentPolicyDeniedException ex)
        {
            await WriteJsonAsync(stream, ex.HttpStatusCode, new { error = ex.Message }).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            await WriteJsonAsync(stream, 400, new { error = ex.Message }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await WriteJsonAsync(stream, 500, new { error = ex.Message }).ConfigureAwait(false);
        }
    }

    private static async Task<HttpReq?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var rawHeader = new MemoryStream();
        var buf = new byte[1];
        int match = 0;
        while (rawHeader.Length < 32 * 1024)
        {
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n == 0)
                return null;
            var b = buf[0];
            rawHeader.WriteByte(b);
            match = (match, b) switch
            {
                (0, (byte)'\r') => 1,
                (1, (byte)'\n') => 2,
                (2, (byte)'\r') => 3,
                (3, (byte)'\n') => 4,
                (_, (byte)'\r') => 1,
                _ => 0,
            };
            if (match == 4)
                break;
        }
        if (match != 4)
            return null;

        var headerText = Encoding.ASCII.GetString(rawHeader.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
            return null;

        var reqParts = lines[0].Split(' ');
        if (reqParts.Length < 2)
            return null;

        var method = reqParts[0].ToUpperInvariant();
        var rawTarget = reqParts[1];
        var qIdx = rawTarget.IndexOf('?');
        var path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (qIdx >= 0 && qIdx + 1 < rawTarget.Length)
        {
            foreach (var pair in rawTarget[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0)
                    query[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        var body = string.Empty;
        if (headers.TryGetValue("content-length", out var lenStr) && int.TryParse(lenStr, out var contentLength) && contentLength > 0)
        {
            if (contentLength > 2 * 1024 * 1024)
                return null;
            var bodyBytes = new byte[contentLength];
            var read = 0;
            while (read < contentLength)
            {
                var n = await stream.ReadAsync(bodyBytes.AsMemory(read, contentLength - read), ct).ConfigureAwait(false);
                if (n == 0)
                    break;
                read += n;
            }
            body = Encoding.UTF8.GetString(bodyBytes, 0, read);
        }

        return new HttpReq(method, path, query, headers, body);
    }

    private static Task WriteJsonAsync(NetworkStream stream, int statusCode, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        return WriteBytesAsync(stream, statusCode, "application/json; charset=utf-8", bytes);
    }

    private static async Task WriteBytesAsync(
        NetworkStream stream,
        int statusCode,
        string contentType,
        byte[] body,
        Dictionary<string, string>? extraHeaders = null)
    {
        var statusText = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            423 => "Locked",
            _ => "Internal Server Error",
        };
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {statusText}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        if (extraHeaders is not null)
        {
            foreach (var kv in extraHeaders)
                sb.Append($"{kv.Key}: {kv.Value}\r\n");
        }
        sb.Append("Connection: close\r\n\r\n");

        var head = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(head).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { await _acceptTask.ConfigureAwait(false); } catch { }
        try
        {
            if (File.Exists(_descriptorPath))
                File.Delete(_descriptorPath);
        }
        catch { }
        _cts.Dispose();
    }

    private sealed record HttpReq(
        string Method,
        string Path,
        Dictionary<string, string> Query,
        Dictionary<string, string> Headers,
        string Body);
}

public sealed class AgentSelectDeviceRequest
{
    public string Device { get; init; } = "";
}

public sealed class AgentShellRequest
{
    public string? Device { get; init; }
    public string Command { get; init; } = "";
    public int? TimeoutSeconds { get; init; }
}

public sealed class AgentActionRequest
{
    public string? Device { get; init; }
    public string Action { get; init; } = "";
    public int? X { get; init; }
    public int? Y { get; init; }
    public int? X1 { get; init; }
    public int? Y1 { get; init; }
    public int? X2 { get; init; }
    public int? Y2 { get; init; }
    public int? DurationMs { get; init; }
    public double? DeltaX { get; init; }
    public double? DeltaY { get; init; }
    public int? KeyCode { get; init; }
    public string? Text { get; init; }
    public string? Package { get; init; }
    public string? Filter { get; init; }
    public bool? ThirdPartyOnly { get; init; }
    public string? SubAction { get; init; }
    public int? CoordWidth { get; init; }
    public int? CoordHeight { get; init; }
}

public sealed record AgentActionResult(
    int TransportId,
    string Serial,
    string DeviceModel,
    string Action,
    string Transport,
    int VideoWidth,
    int VideoHeight,
    string? Output,
    object? Data = null);

public sealed record AgentShellResult(
    int TransportId,
    string Serial,
    string DeviceModel,
    string Command,
    string Output,
    string Transport = "desktop-bridge");

public sealed record AgentScreenResult(
    int TransportId,
    string Serial,
    int Width,
    int Height,
    string Source,
    byte[] Png);
