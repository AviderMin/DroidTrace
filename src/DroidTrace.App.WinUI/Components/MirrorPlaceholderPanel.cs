namespace DroidTrace.App.WinUI.Components;

/// <summary>左侧设备画面面板：实时截图预览（自动首帧/手动刷新/F9 打点联动）与单侧折叠。</summary>
public static class MirrorPlaceholderPanel
{
    public static Element Render(
        bool hasDevice,
        bool isBusy,
        bool screenshotLoading,
        string? lastShot,
        string? screenshotError,
        bool collapsed,
        Action toggleCollapse,
        Action onScreenshot,
        Action<string> onImageFailed)
    {
        if (collapsed)
        {
            return UiKit.PanelCard(
                VStack(12,
                    Button(UiKit.Glyph("\uE76C"), toggleCollapse)
                        .SubtleButton()
                        .AutomationName("展开设备画面面板")
                        .ToolTip("展开设备画面预览"),
                    UiKit.Glyph("\uE8EA", 16)
                        .Foreground(Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center))
                    .HAlign(HorizontalAlignment.Center),
                padding: 8)
                .Width(56);
        }

        var shotBtnContent = screenshotLoading
            ? HStack(8, ProgressRing().IsActive(true).Size(14, 14), TextBlock("截屏中…"))
            : HStack(8, UiKit.Glyph("\uE722"), TextBlock("刷新画面"));

        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(8,
                UiKit.Glyph("\uE8EA", 16).VAlign(VerticalAlignment.Center),
                BodyStrong("设备画面").VAlign(VerticalAlignment.Center))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            Button(shotBtnContent, onScreenshot)
                .IsEnabled(hasDevice && !isBusy && !screenshotLoading)
                .AutomationName("刷新设备画面")
                .ToolTip("通过 ADB screencap 获取当前真机屏幕画面")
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
            var fullPath = Path.GetFullPath(lastShot!);
            var fileUri = new Uri(fullPath).AbsoluteUri;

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
                Grid(
                    columns: [GridSize.Star()],
                    rows: [GridSize.Auto],
                    Caption(string.IsNullOrWhiteSpace(screenshotError) ? Path.GetFileName(fullPath) : screenshotError)
                        .Foreground(string.IsNullOrWhiteSpace(screenshotError) ? Theme.SecondaryText : Theme.SystemCritical)
                        .FontFamily(UiKit.MonoFont)
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .ToolTip(fullPath)
                        .HAlign(HorizontalAlignment.Center))
                    .Grid(row: 1))
                .Set(g => g.RowSpacing = 8);
        }
        else
        {
            viewportBody = VStack(12,
                screenshotLoading
                    ? ProgressRing().IsActive(true).Size(32, 32).HAlign(HorizontalAlignment.Center)
                    : UiKit.Glyph("\uE8EA", 32).Foreground(Theme.SecondaryText).HAlign(HorizontalAlignment.Center),
                BodyStrong(screenshotLoading ? "正在截取真机画面…" : "暂无画面预览")
                    .HAlign(HorizontalAlignment.Center),
                Caption(!string.IsNullOrWhiteSpace(screenshotError)
                    ? screenshotError!
                    : "设备连接后将自动获取首帧画面，也可随时点击右上角「刷新画面」或按 F9 打点同步预览。")
                    .Foreground(string.IsNullOrWhiteSpace(screenshotError) ? Theme.SecondaryText : Theme.SystemCritical)
                    .TextAlignment(TextAlignment.Center)
                    .TextWrapping(TextWrapping.WrapWholeWords),
                hasDevice && !screenshotLoading
                    ? Button(HStack(8, UiKit.Glyph("\uE722"), TextBlock("立即截屏预览")), onScreenshot)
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

        return UiKit.PanelCard(
            Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Auto, GridSize.Star()],
                header.Grid(row: 0),
                viewport.Grid(row: 1))
                .Set(g => g.RowSpacing = 12),
            padding: 12);
    }
}
