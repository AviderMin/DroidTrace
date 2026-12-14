using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Components;

public sealed record ExportDialogProps(ExportVm Export, Action Close);

/// <summary>导出完成弹窗：零摩擦复制 ZIP 到剪贴板、定位文件夹、分栏查看报告摘要与采集明细。</summary>
public sealed class ExportResultDialog : Component<ExportDialogProps>
{
    public override Element Render()
    {
        var export = Props.Export;
        var close = Props.Close;
        var (tab, setTab) = UseState(0);
        var (status, setStatus) = UseState<string?>(null);
        var (statusError, setStatusError) = UseState(false);

        async void Copy()
        {
            try
            {
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(export.ZipPath);
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetStorageItems(new List<Windows.Storage.IStorageItem> { file });
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                setStatusError(false);
                setStatus("已将诊断 ZIP 文件复制到剪贴板，可直接 Ctrl+V 粘贴到微信、飞书、QQ 或 GitHub Issue。");
            }
            catch (Exception ex)
            {
                setStatusError(true);
                setStatus("复制失败：" + ex.Message);
            }
        }

        void Open()
        {
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{export.ZipPath}\"");
            }
            catch (Exception ex)
            {
                setStatusError(true);
                setStatus("打开文件夹失败：" + ex.Message);
            }
        }

        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(8,
                UiKit.Glyph("\uE73E", 20).Foreground(Theme.SystemSuccess).VAlign(VerticalAlignment.Center),
                Subtitle("诊断包已生成").VAlign(VerticalAlignment.Center))
                .Grid(column: 0),
            Button(UiKit.Glyph("\uE711"), close)
                .SubtleButton()
                .AutomationName("关闭导出弹窗")
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12);

        var summaryBanner = Border(
            VStack(8,
                Grid(
                    columns: [GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    BodyStrong(Path.GetFileName(export.ZipPath))
                        .FontFamily(UiKit.MonoFont)
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .ToolTip(export.ZipPath)
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    UiKit.Badge(
                        CaptureFormat.Bytes(export.ZipSizeBytes),
                        Theme.SystemSuccessBackground,
                        Theme.SystemSuccess)
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1))
                    .Set(g => g.ColumnSpacing = 8),
                FlexRow(
                    Caption($"设备：{export.DeviceModel}").Foreground(Theme.SecondaryText),
                    Caption($"耗时：{CaptureFormat.Elapsed(export.ElapsedSec)}").Foreground(Theme.SecondaryText),
                    Caption($"打点：{export.MarkerCount}").Foreground(Theme.SecondaryText),
                    Caption($"崩溃命中：{export.AnomalyCount}")
                        .Foreground(export.AnomalyCount > 0 ? Theme.SystemCritical : Theme.SecondaryText)) with
                {
                    ColumnGap = 16,
                    RowGap = 4,
                    Wrap = FlexWrap.Wrap,
                },
                Grid(
                    columns: [GridSize.Star()],
                    rows: [GridSize.Auto],
                    Caption(export.ZipPath)
                        .Foreground(Theme.TertiaryText)
                        .FontFamily(UiKit.MonoFont)
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .ToolTip(export.ZipPath))))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12);

        var actions = HStack(8,
            Button(HStack(8, UiKit.Glyph("\uE8C8"), TextBlock("复制 ZIP 到剪贴板（可 Ctrl+V）")), Copy)
                .AccentButton()
                .AutomationName("复制诊断 ZIP 到剪贴板"),
            Button(HStack(8, UiKit.Glyph("\uE838"), TextBlock("打开所在文件夹")), Open)
                .AutomationName("打开诊断包所在文件夹"),
            Button("关闭", close));

        var jobRows = export.Jobs.Select(j =>
        {
            var (bg, fg) = j.Status switch
            {
                "Succeeded" => (Theme.SystemSuccessBackground, Theme.SystemSuccess),
                "Failed" => (Theme.SystemCriticalBackground, Theme.SystemCritical),
                _ => (Theme.SystemNeutralBackground, Theme.SecondaryText),
            };
            return (Element)Grid(
                columns: [GridSize.Star(), GridSize.Px(96), GridSize.Px(88), GridSize.Px(76), GridSize.Star()],
                rows: [GridSize.Auto],
                BodyStrong(j.JobId)
                    .FontFamily(UiKit.MonoFont)
                    .TextTrimming(TextTrimming.CharacterEllipsis)
                    .ToolTip(j.JobId)
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 0),
                UiKit.Badge(j.Status, bg, fg).VAlign(VerticalAlignment.Center).Grid(column: 1),
                UiKit.TabularText(Caption(CaptureFormat.Bytes(j.Bytes)).FontFamily(UiKit.MonoFont))
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 2),
                UiKit.TabularText(Caption($"{j.DurationMs} ms").Foreground(Theme.SecondaryText).FontFamily(UiKit.MonoFont))
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 3),
                Caption(string.IsNullOrWhiteSpace(j.Error) ? "—" : j.Error!)
                    .Foreground(string.IsNullOrWhiteSpace(j.Error) ? Theme.TertiaryText : Theme.SystemCritical)
                    .TextTrimming(TextTrimming.CharacterEllipsis)
                    .ToolTip(string.IsNullOrWhiteSpace(j.Error) ? "无异常" : j.Error!)
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 4))
                .Set(g => g.ColumnSpacing = 8)
                .Padding(4)
                .WithKey(j.JobId);
        }).ToArray();

        var detailArea = tab == 0
            ? Border(
                ScrollView(
                    TextBlock(export.SummaryMarkdown)
                        .FontFamily(UiKit.MonoFont)
                        .TextWrapping(TextWrapping.WrapWholeWords)
                        .IsTextSelectionEnabled(true)) with
                {
                    HorizontalScrollMode = ScrollingScrollMode.Disabled,
                })
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(12)
                .MinHeight(180)
                .MaxHeight(280)
            : Border(
                ScrollView(VStack(4, jobRows)))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(12)
                .MinHeight(180)
                .MaxHeight(280);

        var body = VStack(12,
            header,
            summaryBanner,
            actions,
            status is null
                ? null
                : InfoBar(statusError ? "错误" : "完成", status)
                    .Severity(statusError ? InfoBarSeverity.Error : InfoBarSeverity.Success)
                    .IsClosable(false),
            SelectorBar(
                [
                    SelectorBarItem("报告摘要"),
                    SelectorBarItem($"采集明细 ({export.Jobs.Count})"),
                ],
                tab,
                setTab),
            detailArea
        ).Padding(20);

        return Border(body)
            .Background(Theme.Ref("AcrylicBackgroundFillColorDefaultBrush"))
            .WithBorder(Theme.Ref("SurfaceStrokeColorFlyoutBrush"), 1)
            .CornerRadius(8)
            .MinWidth(680)
            .MaxWidth(860)
            .Translation(0, 0, 32)
            .Set(b =>
            {
                b.Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow();
                b.BackgroundSizing = BackgroundSizing.InnerBorderEdge;
            });
    }
}
