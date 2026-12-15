using DroidTrace.Core.Adb;
using DroidTrace.Core.Scrcpy;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace DroidTrace.App.WinUI.Media;

public enum MirrorConnectionState
{
    Idle,
    Connecting,
    Streaming,
    Error,
}

/// <summary>
/// 单台 Android 设备的实时投屏与反控会话控制器：
/// 串联 <see cref="ScrcpySession"/>（video + control socket）与 <see cref="ScrcpyVideoRenderer"/>（MF/D3D11 + SwapChainPanel）。
/// </summary>
public sealed class ScrcpyMirrorController : IAsyncDisposable
{
    private readonly AdbClient _adb;
    private readonly string _serial;
    private readonly int _transportId;
    private readonly string _serverPath;
    private readonly DispatcherQueue? _dispatcher;
    private readonly ScrcpyOptions _options;
    private readonly CancellationTokenSource _cts = new();

    private ScrcpySession? _session;
    private ScrcpyVideoRenderer? _renderer;
    private Task? _pumpTask;
    private SwapChainPanel? _boundPanel;
    private bool _injectWarningReported;

    public ScrcpyMirrorController(
        AdbClient adb,
        string serial,
        int transportId,
        string serverPath,
        DispatcherQueue? dispatcher,
        ScrcpyOptions? options = null)
    {
        _adb = adb;
        _serial = serial;
        _transportId = transportId;
        _serverPath = serverPath;
        _dispatcher = dispatcher;
        var baseOpts = options ?? ScrcpyOptions.LiveMirror;
        var scid = (uint)(Random.Shared.Next(1, int.MaxValue) & 0x7FFF_FFFF);
        _options = baseOpts with { Control = true, Scid = scid };
    }

    public int TransportId => _transportId;
    public string Serial => _serial;
    public MirrorConnectionState State { get; private set; } = MirrorConnectionState.Idle;
    public string? ErrorMessage { get; private set; }
    public bool InputPermissionMissing { get; private set; }
    public int VideoWidth => _renderer?.VideoWidth ?? _session?.VideoWidth ?? 0;
    public int VideoHeight => _renderer?.VideoHeight ?? _session?.VideoHeight ?? 0;
    public double CurrentFps => _renderer?.CurrentFps ?? 0;
    public long TotalFrames => _renderer?.TotalFrames ?? 0;
    public bool IsHardwareAccelerated => _renderer?.IsHardwareAccelerated ?? false;
    public bool HasControl => _session?.HasControl == true;
    public string DecoderName => _renderer?.DecoderName ?? "MediaFoundation";

    public event Action? StateChanged;
    public event Action<string>? WarningRaised;

    public async Task StartAsync(CancellationToken ct = default)
    {
        State = MirrorConnectionState.Connecting;
        ErrorMessage = null;
        StateChanged?.Invoke();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        try
        {
            var session = new ScrcpySession(_adb, _serial, _transportId, _serverPath, _options);
            session.ServerErrorReceived += OnServerError;
            _session = session;

            await session.ConnectVideoAsync(linked.Token).ConfigureAwait(false);
            var hs = session.Handshake ?? throw new InvalidOperationException("scrcpy 握手为空。");

            var renderer = new ScrcpyVideoRenderer();
            renderer.Initialize(hs.Width, hs.Height, hs.CodecId);
            renderer.FrameMetricsUpdated += (_, _, _, _) => StateChanged?.Invoke();
            _renderer = renderer;

            // 立即绑定到已挂载的 SwapChainPanel（如有）
            ReattachPanelOnUiThread();

            State = MirrorConnectionState.Streaming;
            StateChanged?.Invoke();

            _pumpTask = Task.Run(() => RunVideoLoopAsync(session, renderer, _cts.Token), CancellationToken.None);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            State = MirrorConnectionState.Idle;
            StateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            State = MirrorConnectionState.Error;
            ErrorMessage = ex.Message;
            StateChanged?.Invoke();
            // 初始化失败时回收已建立的 scrcpy 会话/渲染器，避免遗留孤儿进程与 socket。
            try { if (_session is not null) await _session.DisposeAsync().ConfigureAwait(false); } catch { }
            try { _renderer?.Dispose(); } catch { }
            _session = null;
            _renderer = null;
            throw;
        }
    }

    /// <summary>在 UI 线程将本会话的 DXGI SwapChain 挂载到指定 <see cref="SwapChainPanel"/>。</summary>
    public void BindPanel(SwapChainPanel? panel, double panelDipWidth = 0, double panelDipHeight = 0)
    {
        _boundPanel = panel;
        if (_renderer is null)
            return;
        _renderer.AttachToPanel(panel);
        if (panelDipWidth > 0 && panelDipHeight > 0)
            _renderer.UpdatePanelTransform(panelDipWidth, panelDipHeight);
    }

    /// <summary>面板尺寸或系统 DPI 缩放改变时更新 DXGI 缩放矩阵。</summary>
    public void UpdatePanelSize(double panelDipWidth, double panelDipHeight)
    {
        _renderer?.UpdatePanelTransform(panelDipWidth, panelDipHeight);
    }

    private void ReattachPanelOnUiThread()
    {
        var panel = _boundPanel;
        var renderer = _renderer;
        if (panel is null || renderer is null)
            return;

        if (_dispatcher is not null && !_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(() =>
            {
                renderer.AttachToPanel(panel);
                if (panel.ActualWidth > 0 && panel.ActualHeight > 0)
                    renderer.UpdatePanelTransform(panel.ActualWidth, panel.ActualHeight);
            });
        }
        else
        {
            renderer.AttachToPanel(panel);
            if (panel.ActualWidth > 0 && panel.ActualHeight > 0)
                renderer.UpdatePanelTransform(panel.ActualWidth, panel.ActualHeight);
        }
    }

    private async Task RunVideoLoopAsync(ScrcpySession session, ScrcpyVideoRenderer renderer, CancellationToken ct)
    {
        try
        {
            await foreach (var packet in session.ReadPacketsAsync(ct).ConfigureAwait(false))
            {
                if (packet.IsSession)
                {
                    renderer.HandleResolutionChanged(packet.Width, packet.Height);
                    StateChanged?.Invoke();
                    continue;
                }

                renderer.FeedPacket(packet.Payload, packet.PtsMicros, packet.IsConfig, packet.IsKeyFrame);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 正常关闭
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                State = MirrorConnectionState.Error;
                ErrorMessage = $"视频流中断：{ex.Message}";
                StateChanged?.Invoke();
            }
        }
    }

    private void OnServerError(string line)
    {
        if (line.Contains("INJECT_EVENTS", StringComparison.OrdinalIgnoreCase)
            || line.Contains("Security Settings", StringComparison.OrdinalIgnoreCase))
        {
            InputPermissionMissing = true;
            if (!_injectWarningReported)
            {
                _injectWarningReported = true;
                WarningRaised?.Invoke("设备拒绝触控注入（INJECT_EVENTS）：请在手机「开发者选项」中开启「USB 调试（安全设置）」后重试。");
                StateChanged?.Invoke();
            }
        }
    }

    // ---------------- 实时控制接口（鼠标/键盘与 Agent 共用） ----------------

    public (int X, int Y) NormalizedToPixel(double nx, double ny)
    {
        var w = Math.Max(1, VideoWidth);
        var h = Math.Max(1, VideoHeight);
        var px = (int)Math.Round(Math.Clamp(nx, 0, 1) * w);
        var py = (int)Math.Round(Math.Clamp(ny, 0, 1) * h);
        return (Math.Clamp(px, 0, w), Math.Clamp(py, 0, h));
    }

    public Task SendTouchNormalizedAsync(byte action, double nx, double ny, CancellationToken ct = default)
    {
        var session = _session;
        if (session is null || !session.HasControl)
            return Task.CompletedTask;
        var (x, y) = NormalizedToPixel(nx, ny);
        return session.SendTouchAsync(action, x, y, ScrcpyControlProtocol.PointerIdGenericFinger, VideoWidth, VideoHeight, ct);
    }

    public Task SendScrollNormalizedAsync(double nx, double ny, float hScroll, float vScroll, CancellationToken ct = default)
    {
        var session = _session;
        if (session is null || !session.HasControl)
            return Task.CompletedTask;
        var (x, y) = NormalizedToPixel(nx, ny);
        return session.SendScrollAsync(x, y, hScroll, vScroll, VideoWidth, VideoHeight, ct);
    }

    public Task TapAsync(int x, int y, int holdMs = 35, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.TapAsync(x, y, holdMs, VideoWidth, VideoHeight, ct);
    }

    public Task LongPressAsync(int x, int y, int holdMs = 650, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.LongPressAsync(x, y, holdMs, VideoWidth, VideoHeight, ct);
    }

    public Task SwipeAsync(int x1, int y1, int x2, int y2, int durationMs = 300, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.SwipeAsync(x1, y1, x2, y2, durationMs, VideoWidth, VideoHeight, ct);
    }

    public Task ScrollAsync(int x, int y, float hScroll, float vScroll, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.SendScrollAsync(x, y, hScroll, vScroll, VideoWidth, VideoHeight, ct);
    }

    public Task PressKeyAsync(int keyCode, int metaState = 0, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.PressKeyAsync(keyCode, metaState, ct);
    }

    public Task SendKeyEventAsync(byte action, int keyCode, int repeat = 0, int metaState = 0, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.SendKeyEventAsync(action, keyCode, repeat, metaState, ct);
    }

    public Task SendTextAsync(string text, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.SendTextAsync(text, ct);
    }

    public Task SendBackOrScreenOnAsync(CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.SendBackOrScreenOnAsync(ct);
    }

    public Task RotateDeviceAsync(CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.RotateDeviceAsync(ct);
    }

    public Task ExpandNotificationsAsync(CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.ExpandNotificationsAsync(ct);
    }

    public Task CollapsePanelsAsync(CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.CollapsePanelsAsync(ct);
    }

    public Task SetDisplayPowerAsync(bool on, CancellationToken ct = default)
    {
        var session = _session ?? throw new InvalidOperationException("实时投屏尚未连接。");
        return session.SetDisplayPowerAsync(on, ct);
    }

    public Task<byte[]?> CaptureLatestPngAsync(CancellationToken ct = default)
        => _renderer?.CaptureLatestPngAsync(ct) ?? Task.FromResult<byte[]?>(null);

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch { }

        var panel = _boundPanel;
        _boundPanel = null;
        if (panel is not null && _renderer is not null)
        {
            try
            {
                if (_dispatcher is not null && !_dispatcher.HasThreadAccess)
                    _dispatcher.TryEnqueue(() => { try { _renderer?.AttachToPanel(null); } catch { } });
                else
                    _renderer.AttachToPanel(null);
            }
            catch { }
        }

        if (_session is not null)
        {
            try { await _session.DisposeAsync().ConfigureAwait(false); } catch { }
            _session = null;
        }

        if (_pumpTask is not null)
        {
            try { await _pumpTask.ConfigureAwait(false); } catch { }
            _pumpTask = null;
        }

        _renderer?.Dispose();
        _renderer = null;
        _cts.Dispose();
    }
}
