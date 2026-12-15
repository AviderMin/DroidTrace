using Microsoft.UI.Xaml.Input;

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
        Microsoft.UI.Xaml.Media.ImageSource? liveFrame,
        int liveW,
        int liveH,
        long liveVersion,
        Action<double, double> onMirrorDown,
        Action<double, double> onMirrorUp,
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

        var hasLive = liveFrame is not null && liveW > 0 && liveH > 0;
        var hasShotFile = !string.IsNullOrEmpty(lastShot) && File.Exists(lastShot);
        Element viewportBody;
        if (hasLive)
        {
            viewportBody = Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Star(), GridSize.Auto],
                (Image("ms-appx:///Assets/AppIcon.ico") with { Stretch = "Uniform" })
                    .AutomationName("实时设备画面")
                    .HAlign(HorizontalAlignment.Stretch)
                    .VAlign(VerticalAlignment.Stretch)
                    .WithKey(liveVersion.ToString())
                    .Set(img =>
                    {
                        if (!ReferenceEquals(img.Source, liveFrame))
                            img.Source = liveFrame;
                        img.Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform;
                    })
                    .OnPointerPressed((_, e) => { if (MapPoint(e, liveW, liveH) is { } p) onMirrorDown(p.X, p.Y); })
                    .OnPointerReleased((_, e) => { if (MapPoint(e, liveW, liveH) is { } p) onMirrorUp(p.X, p.Y); })
                    .Grid(row: 0),
                Caption($"实时画面 · {liveW}×{liveH} · #{liveVersion} · 点击或拖动可操作手机")
                    .Foreground(Theme.SecondaryText)
                    .FontFamily(UiKit.MonoFont)
                    .HAlign(HorizontalAlignment.Center)
                    .Grid(row: 1))
                .Set(g => g.RowSpacing = 6);
        }
        else if (hasShotFile)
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

    /// <summary>把指针位置映射为设备画面上的 0..1 归一化坐标（按 Uniform 缩放与留边校正）。</summary>
    private static (double X, double Y)? MapPoint(PointerRoutedEventArgs e, int imageWidth, int imageHeight)
    {
        if (e.OriginalSource is not FrameworkElement fe)
            return null;

        var aw = fe.ActualWidth;
        var ah = fe.ActualHeight;
        if (aw <= 0 || ah <= 0 || imageWidth <= 0 || imageHeight <= 0)
            return null;

        var scale = Math.Min(aw / imageWidth, ah / imageHeight);
        var dispW = imageWidth * scale;
        var dispH = imageHeight * scale;
        var offX = (aw - dispW) / 2;
        var offY = (ah - dispH) / 2;

        var pos = e.GetCurrentPoint(fe).Position;
        var nx = (pos.X - offX) / dispW;
        var ny = (pos.Y - offY) / dispH;
        if (nx is < 0 or > 1 || ny is < 0 or > 1)
            return null;
        return (Math.Clamp(nx, 0, 1), Math.Clamp(ny, 0, 1));
    }
}
