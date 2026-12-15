using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace DroidTrace.Cli;

/// <summary>
/// 本地 DroidTrace 桌面端 Agent Bridge 客户端：
/// 自动发现 <c>%LOCALAPPDATA%\DroidTrace\agent-bridge.json</c>；桌面端在线时直接复用其活跃 scrcpy 控制链路、
/// GPU 最新帧、目标机绑定与安全策略；遇到 403/423 安全策略拒绝时严格向上抛出，绝不降级绕过。
/// </summary>
public sealed class AgentBridgeClient
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(65),
    };

    private readonly string _descriptorPath;

    public AgentBridgeClient(string? descriptorPath = null)
    {
        _descriptorPath = descriptorPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DroidTrace",
            "agent-bridge.json");
    }

    private BridgeDescriptor? TryLoadLiveDescriptor()
    {
        try
        {
            if (!File.Exists(_descriptorPath))
                return null;
            var raw = File.ReadAllText(_descriptorPath, Encoding.UTF8);
            var desc = JsonSerializer.Deserialize<BridgeDescriptor>(raw, JsonOpts);
            if (desc is null || desc.Port <= 0 || string.IsNullOrWhiteSpace(desc.Token))
                return null;

            try
            {
                using var proc = Process.GetProcessById(desc.Pid);
                if (proc.HasExited)
                    return null;
            }
            catch
            {
                return null;
            }

            return desc;
        }
        catch
        {
            return null;
        }
    }

    public async Task<JsonElement?> TryGetStatusAsync(string? device, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/status" + BuildDeviceQuery(device);
        using var req = CreateRequest(HttpMethod.Get, url, desc.Token);
        try
        {
            using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    public async Task<BridgeScreenFrame?> TryGetScreenAsync(string? device, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/screen" + BuildDeviceQuery(device);
        using var req = CreateRequest(HttpMethod.Get, url, desc.Token);
        using var resp = await SendBridgeAsync(req, "/screen", ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            ThrowForBridgeError(resp.StatusCode, errBody, "/screen");
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length < 8)
            throw new InvalidOperationException("桌面端 Bridge /screen 未返回有效 PNG 画面，未降级执行。");

        var w = TryGetHeaderInt(resp, "X-Screen-Width");
        var h = TryGetHeaderInt(resp, "X-Screen-Height");
        var tid = TryGetHeaderInt(resp, "X-Transport-Id");
        var serial = resp.Headers.TryGetValues("X-Device-Serial", out var sv) ? sv.FirstOrDefault() ?? "" : "";
        var src = resp.Headers.TryGetValues("X-Source", out var vals) ? vals.FirstOrDefault() ?? "bridge" : "bridge";
        return new BridgeScreenFrame(bytes, w, h, tid, serial, src);
    }

    public async Task<JsonElement?> TryGetUiTreeAsync(string? device, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/ui-tree" + BuildDeviceQuery(device);
        using var req = CreateRequest(HttpMethod.Get, url, desc.Token);
        using var resp = await SendBridgeAsync(req, "/ui-tree", ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            ThrowForBridgeError(resp.StatusCode, body, "/ui-tree");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    public async Task<JsonElement?> TrySelectDeviceAsync(string device, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/select-device";
        using var req = CreateJsonPost(url, desc.Token, new { device });
        using var resp = await SendBridgeAsync(req, "/select-device", ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            ThrowForBridgeError(resp.StatusCode, body, "/select-device", "无效的设备标识。");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    public async Task<BridgeActionResult?> TryExecuteActionAsync(object payload, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/action";
        using var req = CreateJsonPost(url, desc.Token, payload);
        using var resp = await SendBridgeAsync(req, "/action", ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            ThrowForBridgeError(resp.StatusCode, body, "/action", "操作参数错误。");

        return JsonSerializer.Deserialize<BridgeActionResult>(body, JsonOpts);
    }

    public async Task<BridgeShellResult?> TryExecuteShellAsync(string? device, string command, int? timeoutSeconds, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null; // 桌面端未运行：合法回落直连 adb

        var url = $"http://127.0.0.1:{desc.Port}/shell";
        using var req = CreateJsonPost(url, desc.Token, new { device, command, timeoutSeconds });
        using var resp = await SendBridgeAsync(req, "/shell", ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            ThrowForBridgeError(resp.StatusCode, body, "/shell", "ADB Shell 参数错误。");

        return JsonSerializer.Deserialize<BridgeShellResult>(body, JsonOpts);
    }

    private static async Task<HttpResponseMessage> SendBridgeAsync(HttpRequestMessage req, string endpoint, CancellationToken ct)
    {
        try
        {
            return await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw; // 取消/超时向上传播，绝不静默降级
        }
        catch (Exception ex)
        {
            // 桌面端在线但请求失败：必须抛出，避免绕过 GUI 的安全开关、目标机锁定与审计。
            throw new InvalidOperationException($"桌面端 Bridge {endpoint} 请求失败，未降级执行。", ex);
        }
    }

    private static void ThrowForBridgeError(HttpStatusCode statusCode, string body, string endpoint, string? badRequestFallback = null)
    {
        ThrowIfPolicyDenied(statusCode, body);
        if (statusCode == HttpStatusCode.BadRequest)
            throw new ArgumentException(TryReadErrorMessage(body) ?? badRequestFallback ?? "请求参数错误。");

        var msg = TryReadErrorMessage(body);
        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(msg)
                ? $"桌面端 Bridge {endpoint} 返回 {(int)statusCode}，未降级执行。"
                : msg);
    }

    private static void ThrowIfPolicyDenied(HttpStatusCode statusCode, string body)
    {
        if (statusCode is HttpStatusCode.Locked or HttpStatusCode.Forbidden)
        {
            var msg = TryReadErrorMessage(body) ?? "DroidTrace 桌面端安全策略拒绝了该操作。";
            throw new InvalidOperationException(msg);
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string token)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("X-DroidTrace-Token", token);
        return req;
    }

    private static HttpRequestMessage CreateJsonPost(string url, string token, object payload)
    {
        var req = CreateRequest(HttpMethod.Post, url, token);
        var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        var content = new ByteArrayContent(jsonBytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        req.Content = content;
        return req;
    }

    private static string BuildDeviceQuery(string? device)
        => string.IsNullOrWhiteSpace(device) ? "" : $"?device={Uri.EscapeDataString(device.Trim())}";

    private static int TryGetHeaderInt(HttpResponseMessage resp, string name)
        => resp.Headers.TryGetValues(name, out var vals) && int.TryParse(vals.FirstOrDefault(), out var v) ? v : 0;

    private static string? TryReadErrorMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                return err.GetString();
        }
        catch { }
        return null;
    }

    private sealed record BridgeDescriptor(int Port, int Pid, string Token);
}

public sealed record BridgeScreenFrame(byte[] Png, int Width, int Height, int TransportId, string Serial, string Source);

public sealed record BridgeActionResult(
    int TransportId,
    string Serial,
    string? DeviceModel,
    string Action,
    string Transport,
    int VideoWidth,
    int VideoHeight,
    string? Output,
    JsonElement? Data = null);

public sealed record BridgeShellResult(
    int TransportId,
    string Serial,
    string? DeviceModel,
    string Command,
    string Output,
    string Transport);
