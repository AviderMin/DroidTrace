using System.Runtime.CompilerServices;
using System.Text;
using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// scrcpy 5.1 会话：推送并启动 scrcpy-server，连接设备端 <c>localabstract:scrcpy</c> 的
/// video/control socket，完成握手，持续产出 H.264/H.265 视频帧，并提供毫秒级双向触控/键盘/剪贴板反控。
/// </summary>
public sealed class ScrcpySession : IAsyncDisposable
{
    private readonly AdbClient _client;
    private readonly int _transportId;
    private readonly ScrcpyServerManager _server;
    private readonly ScrcpyOptions _options;
    private readonly SemaphoreSlim _controlLock = new(1, 1);

    private Stream? _video;
    private Stream? _control;
    private CancellationTokenSource? _drainCts;
    private Task? _drainTask;
    private int _currentWidth;
    private int _currentHeight;
    private long _clipboardSeq;

    public ScrcpySession(AdbClient client, string serial, int transportId, string localServerPath, ScrcpyOptions? options = null)
    {
        _client = client;
        _transportId = transportId;
        _server = new ScrcpyServerManager(client, serial, transportId, localServerPath);
        _server.ServerErrorReceived += line => ServerErrorReceived?.Invoke(line);
        _options = options ?? ScrcpyOptions.Balanced720;
    }

    /// <summary>当设备端 scrcpy-server 输出 ERROR 日志时触发。</summary>
    public event Action<string>? ServerErrorReceived;

    /// <summary>握手结果（设备名 / codec / 初始宽高）。</summary>
    public ScrcpyHandshake? Handshake { get; private set; }

    public string? DeviceName => Handshake?.DeviceName;
    public int VideoWidth => Volatile.Read(ref _currentWidth);
    public int VideoHeight => Volatile.Read(ref _currentHeight);
    public bool HasControl => _control is not null;

    /// <summary>scrcpy-server 日志路径（诊断用）。</summary>
    public string? ServerLogPath => _server.LastLogPath;

    /// <summary>已连接的视频原始流（已消费握手，可直接读视频帧/会话头）。</summary>
    public Stream? VideoStream => _video;

    /// <summary>推送 server、启动，并连接 video（及 control）socket 完成握手。</summary>
    public async Task<Stream> ConnectVideoAsync(CancellationToken ct = default)
    {
        await _server.PushServerAsync(ct).ConfigureAwait(false);
        await _server.StartAsync(_options, ct).ConfigureAwait(false);

        var serviceName = ScrcpyArgs.GetSocketServiceName(_options);
        Exception? last = null;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                _video = await _client.OpenServiceAsync(_transportId, serviceName, ct).ConfigureAwait(false);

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
                    _control = await _client.OpenServiceAsync(_transportId, serviceName, ct).ConfigureAwait(false);

                Handshake = await ScrcpyVideoProtocol.ReadHandshakeAsync(_video, forwardDummyByte: false, ct).ConfigureAwait(false);
                Volatile.Write(ref _currentWidth, Handshake.Width);
                Volatile.Write(ref _currentHeight, Handshake.Height);

                if (_control is not null)
                    StartControlDrain(_control);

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

    /// <summary>读取视频帧与会话头；收到新会话头时同步更新当前视频分辨率以保持触控坐标准确。</summary>
    public async IAsyncEnumerable<ScrcpyVideoPacket> ReadPacketsAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        if (_video is null)
            throw new InvalidOperationException("尚未连接视频 socket，请先调用 ConnectVideoAsync。");

        await foreach (var packet in ScrcpyVideoProtocol.ReadPacketsAsync(_video, ct).ConfigureAwait(false))
        {
            if (packet.IsSession && packet.Width > 0 && packet.Height > 0)
            {
                Volatile.Write(ref _currentWidth, packet.Width);
                Volatile.Write(ref _currentHeight, packet.Height);
            }
            yield return packet;
        }
    }

    /// <summary>注入单次触摸状态（DOWN / MOVE / UP / CANCEL），坐标基于当前视频分辨率。</summary>
    public Task SendTouchAsync(
        byte action,
        int x,
        int y,
        long pointerId = ScrcpyControlProtocol.PointerIdGenericFinger,
        int? screenWidth = null,
        int? screenHeight = null,
        CancellationToken ct = default)
    {
        var w = screenWidth is > 0 ? screenWidth.Value : Math.Max(1, VideoWidth);
        var h = screenHeight is > 0 ? screenHeight.Value : Math.Max(1, VideoHeight);
        var isUp = action is ScrcpyControlProtocol.MotionActionUp or ScrcpyControlProtocol.MotionActionCancel;
        var pressure = isUp ? 0f : 1f;
        var actionButton = action is ScrcpyControlProtocol.MotionActionDown or ScrcpyControlProtocol.MotionActionUp
            ? ScrcpyControlProtocol.MotionButtonPrimary
            : 0;
        var buttons = isUp ? 0 : ScrcpyControlProtocol.MotionButtonPrimary;

        var packet = ScrcpyControlProtocol.EncodeTouchEvent(action, pointerId, x, y, w, h, pressure, actionButton, buttons);
        return SendControlPacketAsync(packet, ct);
    }

    /// <summary>通过 scrcpy control socket 毫秒级点按。</summary>
    public async Task TapAsync(int x, int y, int holdMs = 35, int? screenWidth = null, int? screenHeight = null, CancellationToken ct = default)
    {
        await SendTouchAsync(ScrcpyControlProtocol.MotionActionDown, x, y, ScrcpyControlProtocol.PointerIdGenericFinger, screenWidth, screenHeight, ct).ConfigureAwait(false);
        if (holdMs > 0)
            await Task.Delay(holdMs, ct).ConfigureAwait(false);
        await SendTouchAsync(ScrcpyControlProtocol.MotionActionUp, x, y, ScrcpyControlProtocol.PointerIdGenericFinger, screenWidth, screenHeight, ct).ConfigureAwait(false);
    }

    /// <summary>通过 scrcpy control socket 长按指定坐标。</summary>
    public Task LongPressAsync(int x, int y, int holdMs = 650, int? screenWidth = null, int? screenHeight = null, CancellationToken ct = default)
        => TapAsync(x, y, Math.Clamp(holdMs, 200, 5000), screenWidth, screenHeight, ct);

    /// <summary>通过 scrcpy control socket 插值滑动（每 ~16ms 发送一帧 MOVE，流畅触发系统惯性滚动）。</summary>
    public async Task SwipeAsync(
        int x1, int y1, int x2, int y2,
        int durationMs = 300,
        int? screenWidth = null,
        int? screenHeight = null,
        CancellationToken ct = default)
    {
        var dur = Math.Clamp(durationMs, 40, 5000);
        var steps = Math.Clamp(dur / 16, 4, 60);
        var stepDelay = Math.Max(8, dur / steps);

        await SendTouchAsync(ScrcpyControlProtocol.MotionActionDown, x1, y1, ScrcpyControlProtocol.PointerIdGenericFinger, screenWidth, screenHeight, ct).ConfigureAwait(false);
        for (var i = 1; i < steps; i++)
        {
            await Task.Delay(stepDelay, ct).ConfigureAwait(false);
            var t = (double)i / steps;
            var cx = (int)Math.Round(x1 + (x2 - x1) * t);
            var cy = (int)Math.Round(y1 + (y2 - y1) * t);
            await SendTouchAsync(ScrcpyControlProtocol.MotionActionMove, cx, cy, ScrcpyControlProtocol.PointerIdGenericFinger, screenWidth, screenHeight, ct).ConfigureAwait(false);
        }
        await Task.Delay(stepDelay, ct).ConfigureAwait(false);
        await SendTouchAsync(ScrcpyControlProtocol.MotionActionMove, x2, y2, ScrcpyControlProtocol.PointerIdGenericFinger, screenWidth, screenHeight, ct).ConfigureAwait(false);
        await SendTouchAsync(ScrcpyControlProtocol.MotionActionUp, x2, y2, ScrcpyControlProtocol.PointerIdGenericFinger, screenWidth, screenHeight, ct).ConfigureAwait(false);
    }

    /// <summary>注入滚轮滚动事件（hScroll/vScroll 归一化至 [-1, 1]）。</summary>
    public Task SendScrollAsync(
        int x, int y, float hScroll, float vScroll,
        int? screenWidth = null, int? screenHeight = null,
        CancellationToken ct = default)
    {
        var w = screenWidth is > 0 ? screenWidth.Value : Math.Max(1, VideoWidth);
        var h = screenHeight is > 0 ? screenHeight.Value : Math.Max(1, VideoHeight);
        var packet = ScrcpyControlProtocol.EncodeScrollEvent(x, y, w, h, hScroll, vScroll);
        return SendControlPacketAsync(packet, ct);
    }

    /// <summary>注入单个按键 DOWN 或 UP 事件。</summary>
    public Task SendKeyEventAsync(byte action, int keyCode, int repeat = 0, int metaState = 0, CancellationToken ct = default)
        => SendControlPacketAsync(ScrcpyControlProtocol.EncodeKeyEvent(action, keyCode, repeat, metaState), ct);

    /// <summary>发送一次完整按键（DOWN + UP）。</summary>
    public async Task PressKeyAsync(int keyCode, int metaState = 0, CancellationToken ct = default)
    {
        await SendKeyEventAsync(ScrcpyControlProtocol.KeyActionDown, keyCode, 0, metaState, ct).ConfigureAwait(false);
        await SendKeyEventAsync(ScrcpyControlProtocol.KeyActionUp, keyCode, 0, metaState, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 注入文本：纯可打印 ASCII 走低延迟 <c>INJECT_TEXT</c>；含中文或非 ASCII 字符自动走 <c>SET_CLIPBOARD(paste=true)</c>。
    /// </summary>
    public async Task SendTextAsync(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var isPureAscii = true;
        foreach (var ch in text)
        {
            if (ch < 0x20 || ch > 0x7E)
            {
                isPureAscii = false;
                break;
            }
        }

        if (isPureAscii && Encoding.UTF8.GetByteCount(text) <= ScrcpyControlProtocol.InjectTextMaxBytes)
        {
            await SendControlPacketAsync(ScrcpyControlProtocol.EncodeText(text), ct).ConfigureAwait(false);
            return;
        }

        var seq = Interlocked.Increment(ref _clipboardSeq);
        await SendControlPacketAsync(ScrcpyControlProtocol.EncodeSetClipboard(seq, paste: true, text), ct).ConfigureAwait(false);
    }

    /// <summary>发送返回键（若息屏则优先点亮屏幕）。</summary>
    public async Task SendBackOrScreenOnAsync(CancellationToken ct = default)
    {
        await SendControlPacketAsync(ScrcpyControlProtocol.EncodeBackOrScreenOn(ScrcpyControlProtocol.KeyActionDown), ct).ConfigureAwait(false);
        await SendControlPacketAsync(ScrcpyControlProtocol.EncodeBackOrScreenOn(ScrcpyControlProtocol.KeyActionUp), ct).ConfigureAwait(false);
    }

    /// <summary>请求切换设备旋转方向。</summary>
    public Task RotateDeviceAsync(CancellationToken ct = default)
        => SendControlPacketAsync(ScrcpyControlProtocol.EncodeRotateDevice(), ct);

    /// <summary>展开设备通知栏。</summary>
    public Task ExpandNotificationsAsync(CancellationToken ct = default)
        => SendControlPacketAsync(ScrcpyControlProtocol.EncodeExpandNotificationPanel(), ct);

    /// <summary>收起通知栏/快捷设置面板。</summary>
    public Task CollapsePanelsAsync(CancellationToken ct = default)
        => SendControlPacketAsync(ScrcpyControlProtocol.EncodeCollapsePanels(), ct);

    /// <summary>设置屏幕开关状态。</summary>
    public Task SetDisplayPowerAsync(bool on, CancellationToken ct = default)
        => SendControlPacketAsync(ScrcpyControlProtocol.EncodeSetDisplayPower(on), ct);

    private async Task SendControlPacketAsync(byte[] packet, CancellationToken ct)
    {
        var control = _control ?? throw new InvalidOperationException("当前 scrcpy 会话未开启控制通道。");
        await _controlLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await control.WriteAsync(packet, ct).ConfigureAwait(false);
            await control.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _controlLock.Release();
        }
    }

    private void StartControlDrain(Stream control)
    {
        _drainCts = new CancellationTokenSource();
        var ct = _drainCts.Token;
        _drainTask = Task.Run(async () =>
        {
            var buf = new byte[4096];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var n = await control.ReadAsync(buf, ct).ConfigureAwait(false);
                    if (n == 0)
                        break;
                }
            }
            catch { /* 连接关闭或取消 */ }
        }, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        try { _drainCts?.Cancel(); } catch { }
        try { if (_video is not null) await _video.DisposeAsync().ConfigureAwait(false); } catch { }
        try { if (_control is not null) await _control.DisposeAsync().ConfigureAwait(false); } catch { }
        try { if (_drainTask is not null) await _drainTask.ConfigureAwait(false); } catch { }
        _drainCts?.Dispose();
        _controlLock.Dispose();
        await _server.DisposeAsync().ConfigureAwait(false);
    }
}
