using System.Runtime.CompilerServices;
using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// scrcpy 会话：推送并启动 scrcpy-server，连接设备端 <c>localabstract:scrcpy</c> 的
/// video/control socket，完成 scrcpy 5.x 握手（dummy 字节、设备名、codec id、session 头），
/// 并读取 H.264/H.265 视频帧。渲染（硬解）由上层实现（<see cref="IVideoFrameSink"/> 等）。
/// </summary>
public sealed class ScrcpySession : IAsyncDisposable
{
    private readonly AdbClient _client;
    private readonly int _transportId;
    private readonly ScrcpyServerManager _server;
    private readonly ScrcpyOptions _options;

    private Stream? _video;
    private Stream? _control;

    public ScrcpySession(AdbClient client, string serial, int transportId, string localServerPath, ScrcpyOptions? options = null)
    {
        _client = client;
        _transportId = transportId;
        _server = new ScrcpyServerManager(client, serial, transportId, localServerPath);
        _options = options ?? ScrcpyOptions.Balanced720;
    }

    /// <summary>握手结果（设备名 / codec / 初始宽高）。</summary>
    public ScrcpyHandshake? Handshake { get; private set; }

    public string? DeviceName => Handshake?.DeviceName;
    public int VideoWidth => Handshake?.Width ?? 0;
    public int VideoHeight => Handshake?.Height ?? 0;

    /// <summary>scrcpy-server 日志路径（诊断用）。</summary>
    public string? ServerLogPath => _server.LastLogPath;

    /// <summary>已连接的视频原始流（已消费握手，可直接读视频帧/会话头）。</summary>
    public Stream? VideoStream => _video;

    /// <summary>推送 server、启动，并连接 video（及 control）socket 完成握手。</summary>
    public async Task<Stream> ConnectVideoAsync(CancellationToken ct = default)
    {
        await _server.PushServerAsync(ct).ConfigureAwait(false);
        await _server.StartAsync(_options, ct).ConfigureAwait(false);

        Exception? last = null;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                _video = await _client.OpenServiceAsync(_transportId, "localabstract:scrcpy", ct).ConfigureAwait(false);

                // forward 模式下 server 在首 socket 先发 1 字节 dummy；读不到说明 server 未就绪。
                using (var probe = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    probe.CancelAfter(TimeSpan.FromSeconds(2));
                    var dummy = new byte[1];
                    var n = await _video.ReadAsync(dummy, probe.Token).ConfigureAwait(false);
                    if (n < 1)
                        throw new IOException("scrcpy dummy 字节缺失。");
                }

                if (_options.Control)
                    _control = await _client.OpenServiceAsync(_transportId, "localabstract:scrcpy", ct).ConfigureAwait(false);

                Handshake = await ScrcpyVideoProtocol.ReadHandshakeAsync(_video, forwardDummyByte: false, ct).ConfigureAwait(false);
                return _video;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                last = ex;
                try { if (_video is not null) await _video.DisposeAsync().ConfigureAwait(false); } catch { }
                _video = null;
                try { if (_control is not null) await _control.DisposeAsync().ConfigureAwait(false); } catch { }
                _control = null;
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("无法连接到 scrcpy 视频 socket（server 可能未就绪）。", last);
    }

    /// <summary>读取视频帧与会话头。</summary>
    public async IAsyncEnumerable<ScrcpyVideoPacket> ReadPacketsAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        if (_video is null)
            throw new InvalidOperationException("尚未连接视频 socket，请先调用 ConnectVideoAsync。");

        await foreach (var packet in ScrcpyVideoProtocol.ReadPacketsAsync(_video, ct).ConfigureAwait(false))
            yield return packet;
    }

    public async ValueTask DisposeAsync()
    {
        try { if (_video is not null) await _video.DisposeAsync().ConfigureAwait(false); } catch { }
        try { if (_control is not null) await _control.DisposeAsync().ConfigureAwait(false); } catch { }
        await _server.DisposeAsync().ConfigureAwait(false);
    }
}