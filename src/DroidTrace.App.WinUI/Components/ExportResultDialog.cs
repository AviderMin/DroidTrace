using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;
using DroidTrace.App.WinUI.State;

namespace DroidTrace.App.WinUI.Components;

public sealed record ExportDialogProps(ExportVm Export, Action Close);

/// <summary>导出完成弹窗：复制 ZIP 到剪贴板 / 打开所在文件夹 / 预览报告摘要。</summary>
public sealed class ExportResultDialog : Component<ExportDialogProps>
{
    public override Element Render()
    {
        var export = Props.Export;
        var close = Props.Close;
        var (status, setStatus) = UseState<string?>(null);

        async void Copy()
        {
            try
            {
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(export.ZipPath);
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetStorageItems(new System.Collections.Generic.List<Windows.Storage.IStorageItem> { file });
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                setStatus("已复制 ZIP 到剪贴板，可直接 Ctrl+V 粘贴。");
            }
            catch (Exception ex) { setStatus("复制失败：" + ex.Message); }
        }

        void Open()
        {
            try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{export.ZipPath}\""); }
            catch (Exception ex) { setStatus("打开文件夹失败：" + ex.Message); }
        }

        var jobRows = export.Jobs
            .Select(j => (Element)Body($"{j.JobId}  ·  {j.Status}  ·  {j.Bytes} B  ·  {j.DurationMs} ms  {(string.IsNullOrEmpty(j.Error) ? "" : "· " + j.Error)}"))
            .ToArray();

        var body = VStack(10,
            Title("导出完成"),
            Caption(export.ZipPath),
            HStack(8,
                Button("复制 ZIP 到剪贴板", Copy),
                Button("打开所在文件夹", Open),
                Button("关闭", close)),
            status is null ? Empty() : InfoBar("提示", status),
            SubHeading("采集项状态"),
            VStack(2, jobRows),
            SubHeading("报告摘要"),
            Border(ScrollView(TextBlock(export.SummaryMarkdown).Set(tb => tb.TextWrapping = TextWrapping.Wrap))).MaxHeight(280)
        ).Padding(16);

        return Border(body).Background("#F2202020").CornerRadius(10).MinWidth(660).MaxWidth(840);
    }
}
