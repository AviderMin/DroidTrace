using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Privilege;

namespace DroidTrace.App.WinUI.Components;

/// <summary>顶部多设备紧凑横卡栏：左侧选中指示条、图标底块、点击型号复制信息、内联链路胶囊与右侧 ROOT 状态。</summary>
public static class DeviceStrip
{
    public static Element Render(
        UiSnapshot s,
        Action<DeviceVm> clickDeviceModel,
        Action<int> selectLink,
        Action<DeviceVm> openRootGuide,
        Action<int> toggleAgentTarget,
        Action refreshDevices)
    {
        if (s.Devices.Count == 0)
            return RenderEmptyState(s.IsBusy, refreshDevices).Margin(12, 4, 12, 4);

        var cards = s.Devices
            .Select(d => BuildCard(d, s.Agent.ControlEnabled, clickDeviceModel, selectLink, openRootGuide, toggleAgentTarget))
            .ToArray();

        var scroll = ScrollView(HStack(8, cards)) with
        {
            HorizontalScrollMode = ScrollingScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollingScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
        };

        return Border(scroll).Margin(12, 4, 12, 4);
    }

    private static Element RenderEmptyState(bool isBusy, Action refreshDevices)
    {
        var info = VStack(4,
            BodyStrong("未检测到 Android 设备"),
            Caption("请插入 USB 数据线并开启「USB 调试」，或点击顶栏右上角无线图标进行局域网配对连接。")
                .Foreground(Theme.SecondaryText)
                .TextWrapping(TextWrapping.WrapWholeWords));

        var refreshBtn = Button(
                HStack(8, UiKit.Glyph("\uE72C"), TextBlock("重新扫描")),
                refreshDevices)
            .AccentButton()
            .IsEnabled(!isBusy)
            .AutomationName("重新扫描 ADB 设备");

        return UiKit.PanelCard(
            Grid(
                columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                rows: [GridSize.Auto],
                UiKit.Glyph("\uE8EA", 20).Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center).Grid(column: 0),
                info.VAlign(VerticalAlignment.Center).Grid(column: 1),
                refreshBtn.VAlign(VerticalAlignment.Center).Grid(column: 2))
                .Set(g => g.ColumnSpacing = 12),
            padding: 12);
    }

    private static Element BuildCard(
        DeviceVm d,
        bool agentEnabled,
        Action<DeviceVm> clickDeviceModel,
        Action<int> selectLink,
        Action<DeviceVm> openRootGuide,
        Action<int> toggleAgentTarget)
    {
        var selectionBar = Border(Empty())
            .Width(4)
            .Height(32)
            .CornerRadius(4)
            .VAlign(VerticalAlignment.Center);
        if (d.IsSelected)
            selectionBar = selectionBar.Background(Theme.Accent);

        var iconTile = Border(
                UiKit.Glyph("\uE8EA", 16)
                    .Foreground(d.IsSelected ? Theme.AccentText : Theme.SecondaryText)
                    .Center())
            .Size(36, 36)
            .CornerRadius(8)
            .Background(d.IsSelected ? Theme.SystemAttentionBackground : Theme.LayerFill)
            .VAlign(VerticalAlignment.Center);

        var modelRowBtn = Button(
            Grid(
                columns: [GridSize.Star(), GridSize.Auto, GridSize.Auto],
                rows: [GridSize.Auto],
                BodyStrong(d.Model)
                    .TextTrimming(TextTrimming.CharacterEllipsis)
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 0),
                Caption($"· Android {d.Android}")
                    .Foreground(Theme.SecondaryText)
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 1),
                UiKit.Glyph("\uE8C8", 11)
                    .Foreground(Theme.TertiaryText)
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 2))
                .Set(g => g.ColumnSpacing = 6),
            () => clickDeviceModel(d))
            .SubtleButton()
            .HAlign(HorizontalAlignment.Left)
            .HorizontalContentAlignment(HorizontalAlignment.Left)
            .Padding(4, 2, 4, 2)
            .AutomationName($"选中设备 {d.Model} 并复制机型基本信息")
            .ToolTip($"点击选中并复制机型基本信息：\n{d.CopySummaryText}");

        var linkPills = d.Links.Select(l =>
        {
            var isCurrent = d.IsSelected && l.IsActive;
            var btn = Button(
                    Caption(l.Badge)
                        .SemiBold()
                        .Foreground(isCurrent ? Theme.AccentText : Theme.SecondaryText),
                    () => selectLink(l.TransportId))
                .Padding(8, 2, 8, 2)
                .MinHeight(22)
                .CornerRadius(4)
                .AutomationName($"切换 {d.Model} 到 {l.Badge}")
                .ToolTip($"切换到 {l.Badge} 链路 ({l.Serial}, tid={l.TransportId})");

            var styled = isCurrent
                ? btn.Resources(r => r
                    .Set("ButtonBackground", Theme.SystemAttentionBackground)
                    .Set("ButtonBackgroundPointerOver", Theme.SystemAttentionBackground)
                    .Set("ButtonBackgroundPressed", Theme.SystemAttentionBackground)
                    .Set("ButtonBorderBrush", Theme.SystemAttentionBackground)
                    .Set("ButtonBorderBrushPointerOver", Theme.Accent))
                : btn.SubtleButton();

            return styled.WithKey($"{d.SerialNo}_{l.TransportId}");
        }).ToArray<Element?>();

        var endpointRow = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            Caption(d.Endpoint)
                .Foreground(Theme.TertiaryText)
                .FontFamily(UiKit.MonoFont)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .ToolTip($"链路端点：{d.Endpoint} (tid={d.ActiveTransportId})")
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            HStack(4, linkPills)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 8)
            .Padding(4, 0, 0, 0);

        var centerColumn = VStack(4, modelRowBtn, endpointRow)
            .VAlign(VerticalAlignment.Center);

        Element rootStatusControl = d.RootStatus switch
        {
            RootProbeStatus.Granted =>
                UiKit.StatusPill("\uE73E", "ROOT", Theme.SystemSuccessBackground, Theme.SystemSuccess)
                    .ToolTip(d.RootDetail ?? "已获得 Root (uid=0) 权限"),
            RootProbeStatus.Probing =>
                UiKit.StatusPill("\uE895", "su 检测中", Theme.SystemAttentionBackground, Theme.SystemAttention)
                    .ToolTip("正在尝试 su 请求超级用户权限，请留意手机屏幕提示"),
            _ =>
                Button(
                    HStack(4,
                        UiKit.Glyph("\uE7BA", 12).Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center),
                        Caption("ROOT 未授权").Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center)),
                    () => openRootGuide(d))
                    .Resources(r => r
                        .Set("ButtonBackground", Theme.SystemNeutralBackground)
                        .Set("ButtonBackgroundPointerOver", Theme.ControlFillSecondary)
                        .Set("ButtonBackgroundPressed", Theme.ControlFillTertiary)
                        .Set("ButtonBorderBrush", Theme.ControlStroke)
                        .Set("ButtonBorderBrushPointerOver", Theme.ControlStroke))
                    .CornerRadius(4)
                    .Padding(8, 4, 8, 4)
                    .AutomationName($"{d.Model} ROOT 未授权，点击查看 Magisk 或 KernelSU 授权方法")
                    .ToolTip("su 获取失败，点击查看 Magisk / KernelSU 授权方法并重试"),
        };

        // Agent 目标与实时控制状态按钮（明确标注 Agent 具体控制哪台机子及当前状态）
        string agentGlyph;
        string agentLabel;
        ThemeRef agentBg;
        ThemeRef agentFg;
        string agentTip;

        if (d.IsAgentActive && agentEnabled)
        {
            agentGlyph = "\uE99A";
            agentLabel = "Agent 控制中";
            agentBg = Theme.Accent;
            agentFg = Theme.Ref("TextOnAccentFillColorPrimaryBrush");
            agentTip = $"AI Agent 正在控制 {d.Model}：{d.AgentActionHint ?? "执行中"}\n点击可将 Agent 专属锁定在此设备或解除锁定";
        }
        else if (d.IsAgentTarget && !agentEnabled)
        {
            agentGlyph = "\uE72E";
            agentLabel = d.IsAgentLocked ? "Agent 专属·已暂停" : "Agent 已暂停";
            agentBg = Theme.SystemNeutralBackground;
            agentFg = Theme.SecondaryText;
            agentTip = $"当前目标设备为 {d.Model}，但 AI Agent 介入已暂停（可在投屏栏恢复）";
        }
        else if (d.IsAgentLocked)
        {
            agentGlyph = "\uE72E";
            agentLabel = "Agent 专属";
            agentBg = Theme.SystemAttentionBackground;
            agentFg = Theme.SystemAttention;
            agentTip = $"AI Agent 已专属锁定为 {d.Model} (tid={d.ActiveTransportId})，其他设备受保护；再次点击解除锁定";
        }
        else if (d.IsAgentTarget)
        {
            agentGlyph = "\uE99A";
            agentLabel = "Agent 目标";
            agentBg = Theme.SystemAttentionBackground;
            agentFg = Theme.SystemAttention;
            agentTip = $"当前为 AI Agent 默认控制目标（跟随选中设备）；点击锁定为专属目标机";
        }
        else
        {
            agentGlyph = "\uE99A";
            agentLabel = "指派 Agent";
            agentBg = Theme.SystemNeutralBackground;
            agentFg = Theme.SecondaryText;
            agentTip = $"点击将 AI Agent 控制权专属指派给 {d.Model} (tid={d.ActiveTransportId})";
        }

        var agentBtn = Button(
                HStack(4,
                    UiKit.Glyph(agentGlyph, 11).Foreground(agentFg).VAlign(VerticalAlignment.Center),
                    Caption(agentLabel).SemiBold().Foreground(agentFg).VAlign(VerticalAlignment.Center)),
                () => toggleAgentTarget(d.ActiveTransportId))
            .Resources(r => r
                .Set("ButtonBackground", agentBg)
                .Set("ButtonBackgroundPointerOver", agentBg)
                .Set("ButtonBackgroundPressed", agentBg)
                .Set("ButtonBorderBrush", d.IsAgentActive || d.IsAgentLocked ? Theme.Accent : Theme.ControlStroke)
                .Set("ButtonBorderBrushPointerOver", Theme.Accent))
            .CornerRadius(4)
            .Padding(8, 3, 8, 3)
            .AutomationName($"{d.Model} {agentLabel}")
            .ToolTip(agentTip);

        var rightZone = VStack(4,
            HStack(4,
                d.IsRecording
                    ? UiKit.StatusPill("\uE7C8", "REC", Theme.SystemCriticalBackground, Theme.SystemCritical)
                    : null,
                agentBtn).HAlign(HorizontalAlignment.Right),
            rootStatusControl.HAlign(HorizontalAlignment.Right))
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Center);

        var cardGrid = Grid(
            columns: [GridSize.Auto, GridSize.Auto, GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            selectionBar.Grid(column: 0),
            iconTile.Grid(column: 1),
            centerColumn.Grid(column: 2),
            rightZone.Grid(column: 3))
            .Set(g => g.ColumnSpacing = 10);

        var cardBorder = d.IsAgentActive && agentEnabled
            ? Theme.Accent
            : Theme.CardStroke;

        return Border(cardGrid)
            .Background(Theme.CardBackground)
            .WithBorder(cardBorder, d.IsAgentActive && agentEnabled ? 1.5 : 1)
            .CornerRadius(8)
            .Padding(10, 8, 12, 8)
            .MinWidth(352)
            .MaxWidth(480)
            .WithKey(d.SerialNo);
    }
}
