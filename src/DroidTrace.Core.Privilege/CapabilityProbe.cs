using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Privilege;

/// <summary>设备 ROOT 探测状态。</summary>
public enum RootProbeStatus
{
    Unknown,
    Probing,
    Granted,
    Denied,
}

/// <summary>ROOT (su) 探测结果与可读诊断信息。</summary>
public sealed record RootProbeResult(RootProbeStatus Status, string? Detail);

/// <summary>启动前的能力探测：判定 root / shizuku 后计算能力集。</summary>
public static class CapabilityProbe
{
    private static readonly TimeSpan DefaultRootProbeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>判断命令输出是否代表 uid=0 (root)。</summary>
    public static bool IsRootUidOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return false;
        if (output.Contains("uid=0", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(line.Trim(), "0", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 主动尝试通过 adbd / <c>su</c> 探测 ROOT 权限。
    /// 若设备装有 Magisk，首次调用通常会触发手机端授权弹窗（默认给予 10 秒等待）。
    /// </summary>
    public static async Task<RootProbeResult> ProbeRootAsync(
        AdbClient client,
        int transportId,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout ?? DefaultRootProbeTimeout);
        var token = timeoutCts.Token;

        string? lastOutput = null;
        try
        {
            var uid = await client.ShellAsync(transportId, "id -u", token).ConfigureAwait(false);
            if (IsRootUidOutput(uid))
                return new RootProbeResult(RootProbeStatus.Granted, "adbd 已运行于 root (uid=0)");

            var suOut = await client.ShellAsync(transportId, "su -c \"id -u\" 2>&1", token).ConfigureAwait(false);
            lastOutput = suOut?.Trim();
            if (IsRootUidOutput(suOut))
                return new RootProbeResult(RootProbeStatus.Granted, "已通过 su 获取 root (uid=0)");

            var suIdOut = await client.ShellAsync(transportId, "su -c id 2>&1", token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(suIdOut))
                lastOutput = suIdOut.Trim();
            if (IsRootUidOutput(suIdOut))
                return new RootProbeResult(RootProbeStatus.Granted, "已通过 su 获取 root (uid=0)");
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return new RootProbeResult(
                RootProbeStatus.Denied,
                "等待 su 授权超时（10s），请检查手机屏幕是否弹出了 Magisk 授权框。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            lastOutput = ex.Message;
        }

        return new RootProbeResult(RootProbeStatus.Denied, FormatDeniedDetail(lastOutput));
    }

    private static string FormatDeniedDetail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "su 未返回 uid=0，设备可能未 Root 或尚未授予 Shell Root 权限。";

        if (raw.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("inaccessible", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("No such file", StringComparison.OrdinalIgnoreCase))
        {
            return "未检测到 su 或 Shell 无权限调用 su（KernelSU 请在超级用户中授权 com.android.shell）。";
        }

        if (raw.Contains("denied", StringComparison.OrdinalIgnoreCase)
            || raw.Contains("permission", StringComparison.OrdinalIgnoreCase))
        {
            return "su 拒绝了 Shell 的 Root 请求（请在 Magisk / KernelSU 中允许 Shell 权限）。";
        }

        var singleLine = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length > 140 ? singleLine[..140] + "…" : singleLine;
    }

    /// <summary>运行时探测：主动尝试 id -u / su 判断 root；桥接可用则 shizuku 可用。</summary>
    public static async Task<DevicePrivilegeFacts> DetectAsync(
        AdbClient client,
        int transportId,
        IShizukuBridge? bridge,
        CancellationToken ct = default)
    {
        var rootResult = await ProbeRootAsync(client, transportId, null, ct).ConfigureAwait(false);
        var hasRoot = rootResult.Status == RootProbeStatus.Granted;

        var shizukuAvailable = bridge is not null && await SafeConnectAsync(bridge, ct).ConfigureAwait(false);

        // Shizuku 是否以 root 身份运行应由实际启动身份决定（调用方传入），
        // 不能仅凭设备有 root 就推断；当前所有调用点 bridge=null，安全地置 false。
        return new DevicePrivilegeFacts(hasRoot, shizukuAvailable, false);
    }

    private static async Task<bool> SafeConnectAsync(IShizukuBridge bridge, CancellationToken ct)
    {
        try { return await bridge.ConnectAsync(ct).ConfigureAwait(false); }
        catch { return false; }
    }
}
