namespace DroidTrace.App.WinUI.Components;

/// <summary>左侧设备画面与快捷物理反控面板：支持真实截图预览、物理键注入与折叠让位给日志。</summary>
public static class MirrorPlaceholderPanel
{
    public static Element Render(
        bool hasDevice,
        bool isBusy,
        string? lastShot,
        bool collapsed,
        Action toggleCollapse,
        Action onScreenshot,
        Action<string> onKey)
    {
        if (collapsed)
        {
            return UiKit.PanelCard(
                VStack(12,
                    Button(UiKit.Glyph("\uE76C"), toggleCollapse)
                        .SubtleButton()
                        .AutomationName("展开设备画面面板")
                        .ToolTip("展开设备画面与快捷按键"),
                    UiKit.Glyph("\uE8EA", 16)
                        .Foreground(Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center))
                    .HAlign(HorizontalAlignment.Center),
                padding: 8)
                .Width(56);
        }

        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(8,
                UiKit.Glyph("\uE8EA", 16).VAlign(VerticalAlignment.Center),
                BodyStrong("设备画面").VAlign(VerticalAlignment.Center))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            Button(HStack(8, UiKit.Glyph("\uE722"), TextBlock("截屏")), onScreenshot)
                .IsEnabled(hasDevice && !isBusy)
                .AutomationName("截取设备画面")
                .ToolTip("获取当前真机屏幕截图")
                .Grid(column: 1),
            Button(UiKit.Glyph("\uE76B"), toggleCollapse)
                .SubtleButton()
                .AutomationName("收起设备画面面板")
                .ToolTip("收起设备画面以扩大日志区宽度")
                .Grid(column: 2))
            .Set(g => g.ColumnSpacing = 8);

        var hasShotFile = !string.IsNullOrEmpty(lastShot) && File.Exists(lastShot);
        Element viewportBody;
        if (hasShotFile)
        {
            viewportBody = Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Star(), GridSize.Auto],
                (Image(lastShot!) with { Stretch = "Uniform" })
                    .AutomationName("设备最新截图预览")
                    .Center()
                    .WithKey(lastShot!)
                    .Grid(row: 0),
                Caption(Path.GetFileName(lastShot!))
                    .Foreground(Theme.SecondaryText)
                    .FontFamily(UiKit.MonoFont)
                    .TextTrimming(TextTrimming.CharacterEllipsis)
                    .ToolTip(lastShot!)
                    .HAlign(HorizontalAlignment.Center)
                    .Grid(row: 1))
                .Set(g => g.RowSpacing = 8);
        }
        else
        {
            viewportBody = VStack(12,
                UiKit.Glyph("\uE8EA", 32)
                    .Foreground(Theme.SecondaryText)
                    .HAlign(HorizontalAlignment.Center),
                BodyStrong("暂无画面预览")
                    .HAlign(HorizontalAlignment.Center),
                Caption("点击右上角「截屏」或抓取期间按 F9 打点，即可在此预览高清画面。\nSprint 3 将接入 Scrcpy 实时投屏与 MP4 无损直录。")
                    .Foreground(Theme.SecondaryText)
                    .TextAlignment(TextAlignment.Center)
                    .TextWrapping(TextWrapping.WrapWholeWords),
                hasDevice
                    ? Button(HStack(8, UiKit.Glyph("\uE722"), TextBlock("立即截屏")), onScreenshot)
                        .AccentButton()
                        .IsEnabled(!isBusy)
                        .HAlign(HorizontalAlignment.Center)
                        .AutomationName("立即截取设备画面")
                    : null)
                .Padding(16)
                .Center();
        }

        var viewport = Border(viewportBody)
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(8);

        var keys = Grid(
            columns: [GridSize.Star(), GridSize.Star(), GridSize.Star(), GridSize.Star()],
            rows: [GridSize.Auto],
            KeyButton("\uE72B", "返回", () => onKey("back"), hasDevice && !isBusy).Grid(column: 0),
            KeyButton("\uE80F", "主页", () => onKey("home"), hasDevice && !isBusy).Grid(column: 1),
            KeyButton("\uE737", "任务", () => onKey("recents"), hasDevice && !isBusy).Grid(column: 2),
            KeyButton("\uE7E8", "电源", () => onKey("power"), hasDevice && !isBusy).Grid(column: 3))
            .Set(g => g.ColumnSpacing = 8);

        return UiKit.PanelCard(
            Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                header.Grid(row: 0),
                viewport.Grid(row: 1),
                keys.Grid(row: 2))
                .Set(g => g.RowSpacing = 12),
            padding: 12);
    }

    private static Element KeyButton(string glyph, string label, Action onClick, bool enabled) =>
        Button(
            VStack(4,
                UiKit.Glyph(glyph, 14).HAlign(HorizontalAlignment.Center),
                Caption(label).HAlign(HorizontalAlignment.Center)),
            onClick)
            .IsEnabled(enabled)
            .HAlign(HorizontalAlignment.Stretch)
            .Padding(4, 8, 4, 8)
            .AutomationName($"发送 {label} 按键")
            .ToolTip($"向设备发送 {label} 物理按键");
}
