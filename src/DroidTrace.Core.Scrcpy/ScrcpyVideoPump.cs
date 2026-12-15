using System.Runtime.CompilerServices;

namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// 视频帧接收端。渲染/录制后端实现此接口：真正的硬解渲染（SwapChainPanel + D3D11 / MediaFoundation）
/// 或录制（H.264/H.265 → MP4）都从这里接入。需真机与硬件验证。
/// </summary>
public interface IVideoFrameSink : IAsyncDisposable
{
    /// <summary>收到编解码配置（H.264 SPS/PPS 或 H.265 VPS/SPS/PPS 的 Annex-B 码流）。</summary>
    void OnCodecConfig(byte[] annexBConfig);

    /// <summary>收到一帧编码数据（Annex-B 码流）。</summary>
    void OnFrame(VideoFrame frame);
}

/// <summary>占位实现：丢弃全部数据。用于渲染后端（真机 + D3D11）就绪前的空转场景。</summary>
public sealed class NullVideoFrameSink : IVideoFrameSink
{
    public static NullVideoFrameSink Instance { get; } = new();

    public void OnCodecConfig(byte[] annexBConfig) { }
    public void OnFrame(VideoFrame frame) { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// 把 scrcpy 视频 socket 的帧流泵入 <see cref="IVideoFrameSink"/>：
/// 先消费连接开头的 64 字节设备名，随后逐帧分发 config / frame。
/// </summary>
public static class ScrcpyVideoPump
{
    public static async Task PumpAsync(Stream videoSocket, IVideoFrameSink sink, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(videoSocket);
        ArgumentNullException.ThrowIfNull(sink);

        // 连接建立后先收设备名（64B），丢弃。
        _ = await ScrcpyVideoProtocol.ReadDeviceNameAsync(videoSocket, ct).ConfigureAwait(false);

        await foreach (var pkt in ScrcpyVideoProtocol.ReadPacketsAsync(videoSocket, ct).ConfigureAwait(false))
        {
            if (pkt.IsConfig)
                sink.OnCodecConfig(pkt.Payload);
            else
                sink.OnFrame(new VideoFrame(pkt.PtsMicros, pkt.IsKeyFrame, pkt.Payload));
        }
    }
}
