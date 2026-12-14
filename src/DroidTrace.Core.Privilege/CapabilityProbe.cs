using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Privilege;

/// <summary>启动前的能力探测：判定 root / shizuku 后计算能力集。</summary>
public static class CapabilityProbe
{
    /// <summary>运行时探测：读 id -u 判断 root；桥接可用则 shizuku 可用。</summary>
    public static async Task<DevicePrivilegeFacts> DetectAsync(
        AdbClient client,
        int transportId,
        IShizukuBridge? bridge,
        CancellationToken ct = default)
    {
        var hasRoot = false;
        try
        {
            var uid = (await client.ShellAsync(transportId, "id -u", ct).ConfigureAwait(false)).Trim();
            hasRoot = uid == "0";
        }
        catch (AdbException)
        {
            // shell 不可用时视为非 root
        }

        var shizukuAvailable = bridge is not null && await SafeConnectAsync(bridge, ct).ConfigureAwait(false);

        // 若已 root，Shizuku 也可视作 root 权限运行
        return new DevicePrivilegeFacts(hasRoot, shizukuAvailable, shizukuAvailable && hasRoot);
    }

    private static async Task<bool> SafeConnectAsync(IShizukuBridge bridge, CancellationToken ct)
    {
        try { return await bridge.ConnectAsync(ct).ConfigureAwait(false); }
        catch { return false; }
    }
}
