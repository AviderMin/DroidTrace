using System.Diagnostics;
using DroidTrace.App.WinUI.Media;
using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Scrcpy;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace DroidTrace.App.WinUI.Controls;

/// <summary>
/// 原生 WinUI 3 实时投屏画布：
/// 底层挂载 <see cref="SwapChainPanel"/>（等比居中呈现 D3D11/MF 硬解帧，60fps 零 Reactor 重绘开销），
/// 上层叠加透明输入接收层与 Agent 介入轨迹绘制 <see cref="Canvas"/>。
/// </summary>
public sealed class LiveMirrorSurface : Microsoft.UI.Xaml.Controls.Grid
{
    private readonly Microsoft.UI.Xaml.Controls.Grid _stage;
    private readonly SwapChainPanel _swapChainPanel;
    private readonly Microsoft.UI.Xaml.Controls.Border _inputSurface;
    private readonly Microsoft.UI.Xaml.Controls.Canvas _agentCanvas;
    private readonly DispatcherTimer _agentClearTimer;

    private ScrcpyMirrorController? _controller;
    private int _videoW;
    private int _videoH;
    private bool _dragging;
    private uint _dragPointerId;
    private long _lastMoveTicks;
    private long _lastAgentActionId;

    public LiveMirrorSurface()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = new SolidColorBrush(Colors.Transparent);

        _swapChainPanel = new SwapChainPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        // 几乎完全透明的命中层（alpha=1），确保准确捕获全部鼠标/滚轮/键盘事件
        _inputSurface = new Microsoft.UI.Xaml.Controls.Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            IsTabStop = true,
            UseSystemFocusVisuals = false,
        };

        _agentCanvas = new Microsoft.UI.Xaml.Controls.Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        _stage = new Microsoft.UI.Xaml.Controls.Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(255, 12, 12, 14)),
        };
        _stage.Children.Add(_swapChainPanel);
        _stage.Children.Add(_inputSurface);
        _stage.Children.Add(_agentCanvas);
        Children.Add(_stage);

        _inputSurface.PointerPressed += OnInputPointerPressed;
        _inputSurface.PointerMoved += OnInputPointerMoved;
        _inputSurface.PointerReleased += OnInputPointerReleased;
        _inputSurface.PointerCanceled += OnInputPointerCanceled;
        _inputSurface.PointerCaptureLost += OnInputPointerCaptureLost;
        _inputSurface.PointerWheelChanged += OnInputPointerWheelChanged;
        _inputSurface.KeyDown += OnInputKeyDown;
        _inputSurface.CharacterReceived += OnInputCharacterReceived;

        SizeChanged += (_, _) => UpdateStageBounds();
        _swapChainPanel.SizeChanged += (_, e) => _controller?.UpdatePanelSize(e.NewSize.Width, e.NewSize.Height);
        _swapChainPanel.CompositionScaleChanged += (_, _) =>
        {
            if (_swapChainPanel.ActualWidth > 0 && _swapChainPanel.ActualHeight > 0)
                _controller?.UpdatePanelSize(_swapChainPanel.ActualWidth, _swapChainPanel.ActualHeight);
        };
        Unloaded += (_, _) => DetachController();

        _agentClearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _agentClearTimer.Tick += (_, _) =>
        {
            _agentClearTimer.Stop();
            _agentCanvas.Children.Clear();
        };
    }

    public void UpdateBinding(ScrcpyMirrorController? controller, int videoWidth, int videoHeight, AgentVisualAction? agentAction)
    {
        if (!ReferenceEquals(_controller, controller))
        {
            _controller?.BindPanel(null);
            _controller = controller;
            _controller?.BindPanel(_swapChainPanel, _stage.Width > 0 ? _stage.Width : _swapChainPanel.ActualWidth, _stage.Height > 0 ? _stage.Height : _swapChainPanel.ActualHeight);
            _dragging = false;
        }

        if (videoWidth > 0 && videoHeight > 0 && (videoWidth != _videoW || videoHeight != _videoH))
        {
            _videoW = videoWidth;
            _videoH = videoHeight;
            UpdateStageBounds();
        }
        else if (_stage.Width > 0 && _stage.Height > 0)
        {
            _controller?.UpdatePanelSize(_stage.Width, _stage.Height);
        }

        if (agentAction is not null && agentAction.Id != _lastAgentActionId)
        {
            _lastAgentActionId = agentAction.Id;
            RenderAgentOverlay(agentAction);
        }
    }

    private void DetachController()
    {
        _dragging = false;
        _agentClearTimer.Stop();
        _controller?.BindPanel(null);
        _controller = null;
    }

    private void UpdateStageBounds()
    {
        var aw = ActualWidth;
        var ah = ActualHeight;
        if (aw <= 0 || ah <= 0)
            return;

        var vw = _videoW > 0 ? _videoW : 9;
        var vh = _videoH > 0 ? _videoH : 16;
        var scale = Math.Min(aw / vw, ah / vh);
        var w = Math.Max(32, Math.Floor(vw * scale));
        var h = Math.Max(32, Math.Floor(vh * scale));

        _stage.Width = w;
        _stage.Height = h;
        _controller?.UpdatePanelSize(w, h);
    }

    // ---------------- 鼠标 / 触摸 / 滚轮 / 键盘反控 ----------------

    private (double Nx, double Ny)? GetNormalizedPoint(PointerRoutedEventArgs e)
    {
        var aw = _inputSurface.ActualWidth;
        var ah = _inputSurface.ActualHeight;
        if (aw <= 0 || ah <= 0)
            return null;

        var pos = e.GetCurrentPoint(_inputSurface).Position;
        return (Math.Clamp(pos.X / aw, 0, 1), Math.Clamp(pos.Y / ah, 0, 1));
    }

    private void OnInputPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = _controller;
        if (ctrl is null || !ctrl.HasControl)
            return;

        _inputSurface.Focus(FocusState.Programmatic);
        var props = e.GetCurrentPoint(_inputSurface).Properties;

        if (props.IsRightButtonPressed)
        {
            e.Handled = true;
            _ = FireSafe(() => ctrl.SendBackOrScreenOnAsync());
            return;
        }

        if (props.IsMiddleButtonPressed)
        {
            e.Handled = true;
            _ = FireSafe(() => ctrl.PressKeyAsync(3)); // KEYCODE_HOME
            return;
        }

        if (!props.IsLeftButtonPressed && e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
            return;

        if (GetNormalizedPoint(e) is not { } pt)
            return;

        _dragging = true;
        _dragPointerId = e.Pointer.PointerId;
        _lastMoveTicks = Stopwatch.GetTimestamp();
        _inputSurface.CapturePointer(e.Pointer);
        e.Handled = true;
        _ = FireSafe(() => ctrl.SendTouchNormalizedAsync(ScrcpyControlProtocol.MotionActionDown, pt.Nx, pt.Ny));
    }

    private void OnInputPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _dragPointerId)
            return;

        var ctrl = _controller;
        if (ctrl is null || !ctrl.HasControl)
            return;

        // 限频到 ~120Hz，既丝滑又避免无线链路堆积冗余 MOVE 包
        var now = Stopwatch.GetTimestamp();
        if ((now - _lastMoveTicks) * 1000.0 / Stopwatch.Frequency < 8.0)
            return;
        _lastMoveTicks = now;

        if (GetNormalizedPoint(e) is not { } pt)
            return;

        e.Handled = true;
        _ = FireSafe(() => ctrl.SendTouchNormalizedAsync(ScrcpyControlProtocol.MotionActionMove, pt.Nx, pt.Ny));
    }

    private void OnInputPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _dragPointerId)
            return;

        _dragging = false;
        _inputSurface.ReleasePointerCapture(e.Pointer);
        var ctrl = _controller;
        if (ctrl is null || !ctrl.HasControl)
            return;

        if (GetNormalizedPoint(e) is { } pt)
        {
            e.Handled = true;
            _ = FireSafe(() => ctrl.SendTouchNormalizedAsync(ScrcpyControlProtocol.MotionActionUp, pt.Nx, pt.Ny));
        }
    }

    private void OnInputPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || e.Pointer.PointerId != _dragPointerId)
            return;

        _dragging = false;
        var ctrl = _controller;
        if (ctrl is not null && ctrl.HasControl && GetNormalizedPoint(e) is { } pt)
            _ = FireSafe(() => ctrl.SendTouchNormalizedAsync(ScrcpyControlProtocol.MotionActionCancel, pt.Nx, pt.Ny));
    }

    private void OnInputPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
            return;

        _dragging = false;
        var ctrl = _controller;
        if (ctrl is not null && ctrl.HasControl && GetNormalizedPoint(e) is { } pt)
            _ = FireSafe(() => ctrl.SendTouchNormalizedAsync(ScrcpyControlProtocol.MotionActionUp, pt.Nx, pt.Ny));
    }

    private void OnInputPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = _controller;
        if (ctrl is null || !ctrl.HasControl)
            return;

        if (GetNormalizedPoint(e) is not { } pt)
            return;

        var props = e.GetCurrentPoint(_inputSurface).Properties;
        var delta = Math.Clamp(props.MouseWheelDelta / 120f * 0.6f, -1f, 1f);
        var hScroll = props.IsHorizontalMouseWheel ? delta : 0f;
        var vScroll = props.IsHorizontalMouseWheel ? 0f : delta;
        e.Handled = true;
        _ = FireSafe(() => ctrl.SendScrollNormalizedAsync(pt.Nx, pt.Ny, hScroll, vScroll));
    }

    private async void OnInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = _controller;
        if (ctrl is null || !ctrl.HasControl)
            return;

        var ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);

        // Ctrl+V：将电脑剪贴板文本直接粘贴注入手机（支持中文）
        if (ctrlDown && e.Key == VirtualKey.V)
        {
            e.Handled = true;
            try
            {
                var content = Clipboard.GetContent();
                if (content.Contains(StandardDataFormats.Text))
                {
                    var text = await content.GetTextAsync();
                    if (!string.IsNullOrEmpty(text))
                        await ctrl.SendTextAsync(text);
                }
            }
            catch { /* 忽略剪贴板占用 */ }
            return;
        }

        // F9 留给全局时间轴打点快捷键
        if (e.Key == VirtualKey.F9)
            return;

        var androidKey = MapVirtualKeyToAndroid(e.Key);
        if (androidKey is { } kc)
        {
            e.Handled = true;
            _ = FireSafe(() => ctrl.PressKeyAsync(kc));
        }
    }

    private void OnInputCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        var ctrl = _controller;
        if (ctrl is null || !ctrl.HasControl)
            return;

        var ch = e.Character;
        // 过滤控制字符（回车/退格/ESC 已由 KeyDown 处理）
        if (ch < 0x20 || ch == 0x7F)
            return;

        e.Handled = true;
        _ = FireSafe(() => ctrl.SendTextAsync(ch.ToString()));
    }

    private static int? MapVirtualKeyToAndroid(VirtualKey key) => key switch
    {
        VirtualKey.Escape => 4,     // KEYCODE_BACK
        VirtualKey.Back => 67,      // KEYCODE_DEL
        VirtualKey.Delete => 112,   // KEYCODE_FORWARD_DEL
        VirtualKey.Enter => 66,     // KEYCODE_ENTER
        VirtualKey.Tab => 61,       // KEYCODE_TAB
        VirtualKey.Up => 19,        // KEYCODE_DPAD_UP
        VirtualKey.Down => 20,      // KEYCODE_DPAD_DOWN
        VirtualKey.Left => 21,      // KEYCODE_DPAD_LEFT
        VirtualKey.Right => 22,     // KEYCODE_DPAD_RIGHT
        VirtualKey.Home => 3,       // KEYCODE_HOME
        VirtualKey.PageUp => 92,    // KEYCODE_PAGE_UP
        VirtualKey.PageDown => 93,  // KEYCODE_PAGE_DOWN
        _ => null,
    };

    // ---------------- Agent 介入操作轨迹可视化 ----------------

    private void RenderAgentOverlay(AgentVisualAction act)
    {
        _agentCanvas.Children.Clear();
        var w = _stage.Width > 0 ? _stage.Width : _stage.ActualWidth;
        var h = _stage.Height > 0 ? _stage.Height : _stage.ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        var accent = Color.FromArgb(235, 14, 165, 233); // 天蓝高亮
        var halo = Color.FromArgb(72, 14, 165, 233);

        // 滑动轨迹线
        if (act.X1 is { } sx1 && act.Y1 is { } sy1 && act.X2 is { } sx2 && act.Y2 is { } sy2)
        {
            var px1 = Math.Clamp(sx1, 0, 1) * w;
            var py1 = Math.Clamp(sy1, 0, 1) * h;
            var px2 = Math.Clamp(sx2, 0, 1) * w;
            var py2 = Math.Clamp(sy2, 0, 1) * h;

            var line = new Line
            {
                X1 = px1,
                Y1 = py1,
                X2 = px2,
                Y2 = py2,
                Stroke = new SolidColorBrush(accent),
                StrokeThickness = 3,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            _agentCanvas.Children.Add(line);
            AddMarkerDot(px1, py1, 14, halo, accent);
            AddMarkerDot(px2, py2, 22, halo, accent);
        }
        else if (act.X1 is { } tx && act.Y1 is { } ty)
        {
            var px = Math.Clamp(tx, 0, 1) * w;
            var py = Math.Clamp(ty, 0, 1) * h;
            AddMarkerDot(px, py, 30, halo, accent);
            AddMarkerDot(px, py, 10, accent, Colors.White);
        }

        // 顶部动作提示胶囊
        var badge = new Microsoft.UI.Xaml.Controls.Border
        {
            Background = new SolidColorBrush(Color.FromArgb(215, 12, 74, 110)),
            BorderBrush = new SolidColorBrush(accent),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            Child = new Microsoft.UI.Xaml.Controls.TextBlock
            {
                Text = $"Agent · {act.Summary}",
                Foreground = new SolidColorBrush(Colors.White),
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(120, w - 24),
            },
        };
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(badge, 8);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(badge, 8);
        _agentCanvas.Children.Add(badge);

        _agentClearTimer.Stop();
        _agentClearTimer.Start();
    }

    private void AddMarkerDot(double cx, double cy, double diameter, Color fill, Color stroke)
    {
        var ellipse = new Ellipse
        {
            Width = diameter,
            Height = diameter,
            Fill = new SolidColorBrush(fill),
            Stroke = new SolidColorBrush(stroke),
            StrokeThickness = 2,
        };
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(ellipse, cx - diameter / 2);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(ellipse, cy - diameter / 2);
        _agentCanvas.Children.Add(ellipse);
    }

    private static async Task FireSafe(Func<Task> action)
    {
        try { await action().ConfigureAwait(false); }
        catch { /* 控制注入失败由 scrcpy-server stderr 回调统一提示 */ }
    }
}
