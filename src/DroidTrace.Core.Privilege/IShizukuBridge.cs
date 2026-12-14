namespace DroidTrace.Core.Privilege;

/// <summary>
/// Shizuku 模式下的 Companion 桥接（局域网 WebSocket/TCP 或 ADB 端口转发）。
/// PC 无法直接调用 Android 内部 API，必须经手机端 Companion 转发。
/// </summary>
public interface IShizukuBridge : IAsyncDisposable
{
    Task<bool> ConnectAsync(CancellationToken ct = default);

    /// <summary>调用 Companion 暴露的方法，返回结果流。</summary>
    Task<Stream> InvokeAsync(string method, IReadOnlyDictionary<string, string>? args = null, CancellationToken ct = default);
}
