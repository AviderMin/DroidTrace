using DroidTrace.App.WinUI.Controls;
using DroidTrace.App.WinUI.Media;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

/// <summary>左侧实时镜像投屏面板：scrcpy + Media Foundation/D3D11 + SwapChainPanel 硬解直出、鼠键反控与 Agent 介入联动。</summary>
public static class MirrorPlaceholderPanel
{
    public static Element Render(
        bool hasDevice,
        bool isBusy,
        bool screenshotLoading,
        string? lastShot,
        string? screenshotError,
        LiveMirrorVm mirror,
        AgentStateVm agent,
        ScrcpyMirrorController? activeController,
        bool collapsed,
        Action toggleCollapse,
        Action onReconnectMirror,
        Action onScreenshot,
        Action<bool> onToggleAgentControl,
        Action<string> onImageFailed)
    {
        if (collapsed)
        {
            return UiKit.PanelCard(
                VStack(12,
                    Button(UiKit.Glyph("\uE76C"), toggleCollapse)
                        .SubtleButton()
                        .AutomationName("展开镜像投屏面板")
                        .ToolTip("展开实时镜像投屏"),
                    UiKit.Glyph("\uE8EA", 16)
                        .Foreground(mirror.IsStreaming ? Theme.SystemSuccess : Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center))
                    .HAlign(HorizontalAlignment.Center),
                padding: 8)
                .Width(56);
        }

        var isControllingThis = agent.ControlEnabled
            && agent.State == AgentControlState.Executing
            && agent.TargetTransportId == mirror.TransportId;
        var isTargetOther = agent.TargetTransportId is not null
            && mirror.TransportId is not null
            && agent.TargetTransportId != mirror.TransportId;

        var (agentBtnGlyph, agentBtnText, agentBtnBg, agentBtnFg) = !agent.ControlEnabled
            ? ("\uE72E", "Agent 暂停", Theme.SystemNeutralBackground, Theme.SecondaryText)
            : isControllingThis
                ? ("\uE99A", "Agent 控制中", Theme.Accent, Theme.Ref("TextOnAccentFillColorPrimaryBrush"))
                : isTargetOther && agent.State == AgentControlState.Executing
                    ? ("\uE99A", "控制他机中", Theme.SystemCautionBackground, Theme.SystemCaution)
                    : ("\uE99A", "Agent 就绪", Theme.SystemAttentionBackground, Theme.SystemAttention);

        var targetDesc = string.IsNullOrWhiteSpace(agent.TargetModel)
            ? "未连接设备"
            : $"{agent.TargetModel} (tid={agent.TargetTransportId})" + (agent.TargetLocked ? " · 专属锁定" : " · 跟随选中");
        var agentTip = agent.ControlEnabled
            ? $"AI Agent 控制目标：{targetDesc}\nADB Shell：{(agent.ShellEnabled ? "允许（受安全护栏保护）" : "已禁用")}\n点击暂停 Agent 介入"
            : $"已暂停 AI Agent 介入（当前目标：{targetDesc}）\n点击恢复允许 Agent 介入";

        var agentToggle = Button(
            HStack(4,
                UiKit.Glyph(agentBtnGlyph, 12).Foreground(agentBtnFg).VAlign(VerticalAlignment.Center),
                Caption(agentBtnText).SemiBold().Foreground(agentBtnFg).VAlign(VerticalAlignment.Center)),
            () => onToggleAgentControl(!agent.ControlEnabled))
            .Padding(8, 4, 8, 4)
            .Resources(r => r
                .Set("ButtonBackground", agentBtnBg)
                .Set("ButtonBackgroundPointerOver", agentBtnBg)
                .Set("ButtonBorderBrush", isControllingThis ? Theme.Accent : Theme.SurfaceStroke))
            .AutomationName(agent.ControlEnabled ? "允许 AI Agent 介入操作（点击暂停）" : "已暂停 AI Agent 介入（点击允许）")
            .ToolTip(agentTip);

        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto, GridSize.Auto, GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(8,
                UiKit.Glyph("\uE8EA", 16)
                    .Foreground(mirror.IsStreaming ? Theme.AccentText : Theme.PrimaryText)
                    .VAlign(VerticalAlignment.Center),
                BodyStrong("镜像投屏").VAlign(VerticalAlignment.Center))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            agentToggle
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1),
            Button(UiKit.Glyph("\uE72C", 13), onReconnectMirror)
                .SubtleButton()
                .IsEnabled(hasDevice && !mirror.IsConnecting)
                .AutomationName("重新连接实时投屏")
                .ToolTip("重启 scrcpy 实时投屏连接")
                .Grid(column: 2),
            Button(
                screenshotLoading
                    ? ProgressRing().IsActive(true).Size(13, 13)
                    : UiKit.Glyph("\uE722", 13),
                onScreenshot)
                .SubtleButton()
                .IsEnabled(hasDevice && !isBusy && !screenshotLoading)
                .AutomationName("截取当前屏幕 PNG")
                .ToolTip("保存一帧真机高清截图 PNG")
                .Grid(column: 3),
            Button(UiKit.Glyph("\uE76B", 13), toggleCollapse)
                .SubtleButton()
                .AutomationName("收起镜像投屏面板")
                .ToolTip("收起左侧投屏以扩大日志与性能区")
                .Grid(column: 4))
            .Set(g => g.ColumnSpacing = 4);

        var hasLiveSurface = activeController is not null && (mirror.IsStreaming || mirror.IsConnecting);
        var hasShotFile = !string.IsNullOrEmpty(lastShot) && File.Exists(lastShot);

        Element viewportBody;
        if (hasLiveSurface)
        {
            var hintText = mirror.InputPermissionMissing
                ? "请在手机「开发者选项」开启「USB 调试（安全设置）」以启用触控"
                : isControllingThis && !string.IsNullOrWhiteSpace(agent.ActiveActionSummary)
                    ? $"Agent 正在操作：{agent.ActiveActionSummary}"
                    : isTargetOther && !string.IsNullOrWhiteSpace(agent.TargetModel)
                        ? $"Agent 当前目标：{agent.TargetModel} · {mirror.Width}×{mirror.Height}"
                        : mirror.IsStreaming
                            ? $"{mirror.Width}×{mirror.Height} · 左键触控/拖拽 · 右键返回 · 滚轮/键盘直输"
                            : "正在启动 scrcpy 5.1 并初始化实时投屏…";

            // 使用持久化原生 LiveMirrorSurface 承载 SwapChainPanel，彻底避免 Reactor 重绘引起视频闪烁
            var surfaceHost = Border(Empty())
                .HAlign(HorizontalAlignment.Stretch)
                .VAlign(VerticalAlignment.Stretch)
                .WithKey("scrcpy_swapchain_host")
                .Set(border =>
                {
                    if (border.Child is not LiveMirrorSurface surface)
                    {
                        surface = new LiveMirrorSurface();
                        border.Child = surface;
                    }
                    surface.UpdateBinding(activeController, mirror.Width, mirror.Height, mirror.LastAgentAction);
                });

            viewportBody = Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Star(), GridSize.Auto],
                Grid(
                    columns: [GridSize.Star()],
                    rows: [GridSize.Star()],
                    surfaceHost.Grid(row: 0),
                    When(mirror.IsConnecting && mirror.FrameCount == 0, () =>
                        VStack(10,
                            ProgressRing().IsActive(true).Size(28, 28).HAlign(HorizontalAlignment.Center),
                            Caption("正在建立 scrcpy 低延迟投屏…")
                                .Foreground(Theme.SecondaryText)
                                .HAlign(HorizontalAlignment.Center))
                            .Center()
                            .Grid(row: 0)))
                    .Grid(row: 0),
                Caption(hintText)
                    .Foreground(mirror.InputPermissionMissing ? Theme.SystemCaution : Theme.SecondaryText)
                    .FontFamily(UiKit.MonoFont)
                    .TextTrimming(TextTrimming.CharacterEllipsis)
                    .ToolTip(hintText)
                    .HAlign(HorizontalAlignment.Center)
                    .Grid(row: 1))
                .Set(g => g.RowSpacing = 6);
        }
        else if (hasShotFile)
        {
            var fullPath = Path.GetFullPath(lastShot!);
            var fileUri = new Uri(fullPath).AbsoluteUri;
            var footerText = !string.IsNullOrWhiteSpace(mirror.Error)
                ? $"投屏未启动（{mirror.Error}）· 当前显示静态截屏"
                : string.IsNullOrWhiteSpace(screenshotError)
                    ? Path.GetFileName(fullPath)
                    : screenshotError!;

            viewportBody = Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Star(), GridSize.Auto],
                (Image(fileUri) with { Stretch = "Uniform" })
                    .AutomationName("设备屏幕预览图")
                    .HAlign(HorizontalAlignment.Stretch)
                    .VAlign(VerticalAlignment.Stretch)
                    .ImageFailed(onImageFailed)
                    .Set(img =>
                    {
                        if (!Equals(img.Tag, fullPath))
                        {
                            img.Tag = fullPath;
                            img.Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform;
                            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage
                            {
                                CreateOptions = Microsoft.UI.Xaml.Media.Imaging.BitmapCreateOptions.IgnoreImageCache,
                                UriSource = new Uri(fullPath),
                            };
                            img.Source = bmp;
                        }
                    })
                    .WithKey(fullPath)
                    .Grid(row: 0),
                Caption(footerText)
                    .Foreground(!string.IsNullOrWhiteSpace(mirror.Error) || !string.IsNullOrWhiteSpace(screenshotError)
                        ? Theme.SystemCaution
                        : Theme.SecondaryText)
                    .FontFamily(UiKit.MonoFont)
                    .TextTrimming(TextTrimming.CharacterEllipsis)
                    .ToolTip(footerText)
                    .HAlign(HorizontalAlignment.Center)
                    .Grid(row: 1))
                .Set(g => g.RowSpacing = 8);
        }
        else
        {
            var errMsg = !string.IsNullOrWhiteSpace(mirror.Error) ? mirror.Error : screenshotError;
            viewportBody = VStack(12,
                mirror.IsConnecting || screenshotLoading
                    ? ProgressRing().IsActive(true).Size(32, 32).HAlign(HorizontalAlignment.Center)
                    : UiKit.Glyph("\uE8EA", 32).Foreground(Theme.SecondaryText).HAlign(HorizontalAlignment.Center),
                BodyStrong(hasDevice ? "实时投屏就绪" : "等待设备连接")
                    .HAlign(HorizontalAlignment.Center),
                Caption(!string.IsNullOrWhiteSpace(errMsg)
                    ? errMsg!
                    : "连接 Android 设备后自动启用 scrcpy + D3D11 硬件解码投屏，支持鼠标触控、键盘输入与 AI Agent 实时介入。")
                    .Foreground(!string.IsNullOrWhiteSpace(errMsg) ? Theme.SystemCaution : Theme.SecondaryText)
                    .TextAlignment(TextAlignment.Center)
                    .TextWrapping(TextWrapping.WrapWholeWords),
                hasDevice
                    ? HStack(8,
                        Button(HStack(6, UiKit.Glyph("\uE7F4"), TextBlock("启动实时投屏")), onReconnectMirror)
                            .AccentButton()
                            .IsEnabled(!mirror.IsConnecting)
                            .AutomationName("启动实时镜像投屏"),
                        Button(HStack(6, UiKit.Glyph("\uE722"), TextBlock("截屏")), onScreenshot)
                            .IsEnabled(!isBusy && !screenshotLoading)
                            .AutomationName("截取设备画面"))
                        .HAlign(HorizontalAlignment.Center)
                    : null)
                .Padding(16)
                .Center();
        }

        var viewport = Border(viewportBody)
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(8);

        return UiKit.PanelCard(
            Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Auto, GridSize.Star()],
                header.Grid(row: 0),
                viewport.Grid(row: 1))
                .Set(g => g.RowSpacing = 10),
            padding: 12);
    }
}
