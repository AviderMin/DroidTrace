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
        HttpResponseMessage resp;
        try
        {
            resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }

        using (resp)
        {
            if (resp.StatusCode is HttpStatusCode.Locked or HttpStatusCode.Forbidden)
            {
                var errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                throw new InvalidOperationException(TryReadErrorMessage(errBody) ?? "桌面端安全策略拒绝了该请求。");
            }
            if (!resp.IsSuccessStatusCode)
                return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length < 8)
                return null;

            var w = TryGetHeaderInt(resp, "X-Screen-Width");
            var h = TryGetHeaderInt(resp, "X-Screen-Height");
            var tid = TryGetHeaderInt(resp, "X-Transport-Id");
            var serial = resp.Headers.TryGetValues("X-Device-Serial", out var sv) ? sv.FirstOrDefault() ?? "" : "";
            var src = resp.Headers.TryGetValues("X-Source", out var vals) ? vals.FirstOrDefault() ?? "bridge" : "bridge";
            return new BridgeScreenFrame(bytes, w, h, tid, serial, src);
        }
    }

    public async Task<JsonElement?> TryGetUiTreeAsync(string? device, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/ui-tree" + BuildDeviceQuery(device);
        using var req = CreateRequest(HttpMethod.Get, url, desc.Token);
        HttpResponseMessage resp;
        try
        {
            resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            ThrowIfPolicyDenied(resp.StatusCode, body);
            if (!resp.IsSuccessStatusCode)
                return null;
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
    }

    public async Task<JsonElement?> TrySelectDeviceAsync(string device, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/select-device";
        using var req = CreateJsonPost(url, desc.Token, new { device });
        HttpResponseMessage resp;
        try
        {
            resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            ThrowIfPolicyDenied(resp.StatusCode, body);
            if (resp.StatusCode == HttpStatusCode.BadRequest)
                throw new ArgumentException(TryReadErrorMessage(body) ?? "无效的设备标识。");
            if (!resp.IsSuccessStatusCode)
                return null;
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
    }

    public async Task<BridgeActionResult?> TryExecuteActionAsync(object payload, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/action";
        using var req = CreateJsonPost(url, desc.Token, payload);

        HttpResponseMessage resp;
        try
        {
            resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            ThrowIfPolicyDenied(resp.StatusCode, body);
            if (resp.StatusCode == HttpStatusCode.BadRequest)
                throw new ArgumentException(TryReadErrorMessage(body) ?? "操作参数错误。");
            if (!resp.IsSuccessStatusCode)
                return null;

            return JsonSerializer.Deserialize<BridgeActionResult>(body, JsonOpts);
        }
    }

    public async Task<BridgeShellResult?> TryExecuteShellAsync(string? device, string command, int? timeoutSeconds, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/shell";
        using var req = CreateJsonPost(url, desc.Token, new { device, command, timeoutSeconds });

        HttpResponseMessage resp;
        try
        {
            resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            ThrowIfPolicyDenied(resp.StatusCode, body);
            if (resp.StatusCode == HttpStatusCode.BadRequest)
                throw new ArgumentException(TryReadErrorMessage(body) ?? "ADB Shell 参数错误。");
            if (!resp.IsSuccessStatusCode)
                return null;

            return JsonSerializer.Deserialize<BridgeShellResult>(body, JsonOpts);
        }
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
