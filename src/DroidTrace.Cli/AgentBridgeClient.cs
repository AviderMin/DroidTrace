using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace DroidTrace.Cli;

/// <summary>
/// 本地 DroidTrace 桌面端 Agent Bridge 客户端：
/// 自动发现 <c>%LOCALAPPDATA%\DroidTrace\agent-bridge.json</c>；桌面端在线时直接复用其活跃 scrcpy 控制链路与 GPU 最新帧，
/// 并在左侧实时投屏画布上同步渲染 Agent 操作轨迹；桌面端未运行时返回 null 以便无缝降级至原生 ADB。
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
        Timeout = TimeSpan.FromSeconds(10),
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
        try
        {
            using var resp = await SharedHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length < 8)
                return null;

            var w = TryGetHeaderInt(resp, "X-Screen-Width");
            var h = TryGetHeaderInt(resp, "X-Screen-Height");
            var tid = TryGetHeaderInt(resp, "X-Transport-Id");
            var src = resp.Headers.TryGetValues("X-Source", out var vals) ? vals.FirstOrDefault() ?? "bridge" : "bridge";
            return new BridgeScreenFrame(bytes, w, h, tid, src);
        }
        catch
        {
            return null;
        }
    }

    public async Task<JsonElement?> TryGetUiTreeAsync(string? device, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/ui-tree" + BuildDeviceQuery(device);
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

    public async Task<BridgeActionResult?> TryExecuteActionAsync(object payload, CancellationToken ct)
    {
        var desc = TryLoadLiveDescriptor();
        if (desc is null)
            return null;

        var url = $"http://127.0.0.1:{desc.Port}/action";
        using var req = CreateRequest(HttpMethod.Post, url, desc.Token);
        var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        var content = new ByteArrayContent(jsonBytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        req.Content = content;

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
            // 用户在桌面端显式锁定/暂停 Agent 介入时，必须尊重用户意图并明确向上抛出，不得绕过
            if (resp.StatusCode == HttpStatusCode.Locked)
            {
                var msg = TryReadErrorMessage(body) ?? "用户已在 DroidTrace 桌面端暂停 AI Agent 介入操控。";
                throw new InvalidOperationException(msg);
            }

            if (!resp.IsSuccessStatusCode)
                return null;

            return JsonSerializer.Deserialize<BridgeActionResult>(body, JsonOpts);
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string token)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("X-DroidTrace-Token", token);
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

public sealed record BridgeScreenFrame(byte[] Png, int Width, int Height, int TransportId, string Source);

public sealed record BridgeActionResult(
    int TransportId,
    string Serial,
    string Action,
    string Transport,
    int VideoWidth,
    int VideoHeight,
    string? Output);
