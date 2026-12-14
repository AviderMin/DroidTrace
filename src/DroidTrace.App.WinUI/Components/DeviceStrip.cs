using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

/// <summary>顶部多设备卡片条：支持物理聚合、单机链路热切换（USB / Wi-Fi / TLS）与空态引导。</summary>
public static class DeviceStrip
{
    public static Element Render(
        UiSnapshot s,
        Action<int> selectLink,
        Action openWireless,
        Action refreshDevices)
    {
        if (s.Devices.Count == 0)
            return RenderEmptyState(s.IsBusy, openWireless, refreshDevices).Margin(12, 4, 12, 4);

        var cards = s.Devices
            .Select(d => BuildCard(d, selectLink))
            .ToArray();

        var scroll = ScrollView(HStack(8, cards)) with
        {
            HorizontalScrollMode = ScrollingScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollingScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollingScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollingScrollBarVisibility.Hidden,
        };

        var addWirelessBtn = Button(
                HStack(8, UiKit.Glyph("\uE701"), TextBlock("无线连接")),
                openWireless)
            .AutomationName("打开无线连接与配对弹窗")
            .ToolTip("局域网 mDNS 自动发现、IP 直连或 Android 11+ 无线配对")
            .VAlign(VerticalAlignment.Center);

        return Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            scroll.Grid(column: 0),
            addWirelessBtn.Grid(column: 1))
            .Set(g => g.ColumnSpacing = 8)
            .Margin(12, 4, 12, 4);
    }

    private static Element RenderEmptyState(bool isBusy, Action openWireless, Action refreshDevices)
    {
        var info = VStack(4,
            BodyStrong("未检测到 Android 设备"),
            Caption("请插入 USB 数据线并开启「USB 调试」，或通过局域网无线调试直连 / 配对。")
                .Foreground(Theme.SecondaryText)
                .TextWrapping(TextWrapping.WrapWholeWords));

        var actions = HStack(8,
            Button(HStack(8, UiKit.Glyph("\uE72C"), TextBlock("重新扫描")), refreshDevices)
                .IsEnabled(!isBusy)
                .AutomationName("重新扫描 ADB 设备"),
            Button(HStack(8, UiKit.Glyph("\uE701"), TextBlock("无线连接")), openWireless)
                .AccentButton()
                .AutomationName("打开无线连接与配对"));

        return UiKit.PanelCard(
            Grid(
                columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                rows: [GridSize.Auto],
                UiKit.Glyph("\uE8EA", 20).Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center).Grid(column: 0),
                info.VAlign(VerticalAlignment.Center).Grid(column: 1),
                actions.VAlign(VerticalAlignment.Center).Grid(column: 2))
                .Set(g => g.ColumnSpacing = 12),
            padding: 12);
    }

    private static Element BuildCard(DeviceVm d, Action<int> selectLink)
    {
        var headerBtn = Button(
            Grid(
                columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                rows: [GridSize.Auto],
                UiKit.Glyph("\uE8EA", 16)
                    .Foreground(d.IsSelected ? Theme.AccentText : Theme.SecondaryText)
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 0),
                BodyStrong(d.Model)
                    .TextTrimming(TextTrimming.CharacterEllipsis)
                    .ToolTip($"{d.Model} ({d.SerialNo})")
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 1),
                (d.IsRecording
                    ? UiKit.StatusPill("\uE7C8", "REC", Theme.SystemCriticalBackground, Theme.SystemCritical)
                    : Empty())
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 2))
                .Set(g => g.ColumnSpacing = 8),
            () => selectLink(d.ActiveTransportId))
            .SubtleButton()
            .HAlign(HorizontalAlignment.Stretch)
            .HorizontalContentAlignment(HorizontalAlignment.Stretch)
            .Padding(4)
            .AutomationName($"选择设备 {d.Model}");

        var modeBg = d.ModeBadge == "ROOT" ? Theme.SystemCriticalBackground : Theme.SystemNeutralBackground;
        var modeFg = d.ModeBadge == "ROOT" ? Theme.SystemCritical : Theme.SecondaryText;

        var metaRow = Grid(
            columns: [GridSize.Auto, GridSize.Auto, GridSize.Star()],
            rows: [GridSize.Auto],
            Caption($"Android {d.Android}")
                .Foreground(Theme.SecondaryText)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            UiKit.Badge(d.ModeBadge, modeBg, modeFg)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1),
            Caption(d.Endpoint)
                .Foreground(Theme.TertiaryText)
                .FontFamily(UiKit.MonoFont)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .ToolTip($"链路端点：{d.Endpoint} (tid={d.ActiveTransportId})")
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 2))
            .Set(g => g.ColumnSpacing = 8)
            .Padding(4, 0, 4, 0);

        var linkChips = d.Links.Select(l =>
        {
            var isCurrent = d.IsSelected && l.IsActive;
            var label = isCurrent ? $"{l.Badge} ✓" : l.Badge;
            var btn = Button(label, () => selectLink(l.TransportId))
                .Padding(8, 4, 8, 4)
                .AutomationName($"切换 {d.Model} 到 {l.Badge}")
                .ToolTip($"切换到 {l.Badge} 链路 ({l.Serial}, tid={l.TransportId})");

            return (isCurrent ? btn.AccentButton() : btn)
                .WithKey($"{d.SerialNo}_{l.TransportId}");
        }).ToArray<Element?>();

        var cardContent = VStack(8,
            headerBtn,
            metaRow,
            HStack(8, linkChips).Padding(4, 0, 4, 0));

        return Border(cardContent)
            .Background(Theme.CardBackground)
            .WithBorder(d.IsSelected ? Theme.Accent : Theme.CardStroke, d.IsSelected ? 2 : 1)
            .CornerRadius(8)
            .Padding(8)
            .MinWidth(260)
            .MaxWidth(340)
            .WithKey(d.SerialNo);
    }
}
