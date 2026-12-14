using DroidTrace.App.WinUI.Controls;
using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Components;

/// <summary>右侧多标签诊断工作区：实时日志流、采集任务明细与 F9 时间轴打点记录。</summary>
public static class LogViewerPanel
{
    private static readonly (string Key, string Label)[] LevelFilters =
    [
        ("ALL", "全部"),
        ("V", "V"),
        ("D", "D"),
        ("I", "I"),
        ("W", "W"),
        ("E", "E"),
        ("F", "F"),
    ];

    public static Element Render(
        UiSnapshot snap,
        IReadOnlyList<LogRow> filteredLogs,
        PerfSnapshotVm perf,
        int activeTab,
        string level,
        string keyword,
        bool paused,
        bool perfPaused,
        Action<int> setActiveTab,
        Action<string> setLevel,
        Action<string> setKeyword,
        Action<bool> setPaused,
        Action<bool> setPerfPaused,
        Action onClearLogs,
        Action onClearPerf,
        Action<string> onPreviewScreenshot)
    {
        var tabs = SelectorBar(
            [
                SelectorBarItem("实时日志"),
                SelectorBarItem($"采集任务 ({snap.Jobs.Count})"),
                SelectorBarItem($"打点记录 ({snap.Markers.Count})"),
                SelectorBarItem("性能监控"),
            ],
            activeTab,
            setActiveTab);

        var statsText = activeTab switch
        {
            1 => $"{snap.Jobs.Count(j => j.Status == "Succeeded")}/{snap.Jobs.Count} 项完成",
            2 => $"共 {snap.Markers.Count} 个时间轴节点",
            3 => $"{perf.Samples.Count:N0} 次采样",
            _ => $"{filteredLogs.Count:N0} / {snap.TotalLogCount:N0} 行",
        };

        var topBar = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            tabs.Grid(column: 0),
            UiKit.TabularText(Caption(statsText).Foreground(Theme.SecondaryText))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 12);

        var content = activeTab switch
        {
            1 => BuildJobsView(snap.Jobs),
            2 => BuildMarkersView(snap.Markers, onPreviewScreenshot),
            3 => PerfMonitorPanel.Render(snap.Devices.Count > 0, perf, perfPaused, setPerfPaused, onClearPerf),
            _ => BuildLogsView(snap, filteredLogs, level, keyword, paused, setLevel, setKeyword, setPaused, onClearLogs),
        };

        return UiKit.PanelCard(
            Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Auto, GridSize.Star()],
                topBar.Grid(row: 0),
                content.Grid(row: 1))
                .Set(g => g.RowSpacing = 8),
            padding: 12);
    }

    private static Element BuildLogsView(
        UiSnapshot snap,
        IReadOnlyList<LogRow> filteredLogs,
        string level,
        string keyword,
        bool paused,
        Action<string> setLevel,
        Action<string> setKeyword,
        Action<bool> setPaused,
        Action onClearLogs)
    {
        var levelButtons = LevelFilters.Select(item =>
        {
            var isSelected = string.Equals(level, item.Key, StringComparison.OrdinalIgnoreCase);
            var btn = Button(item.Label, () => setLevel(item.Key))
                .Padding(8, 4, 8, 4)
                .AutomationName($"筛选日志级别 {item.Label}");
            return (isSelected ? btn.AccentButton() : btn).WithKey($"{item.Key}_{isSelected}");
        }).ToArray<Element?>();

        var toolbar = FlexRow(
            HStack(4, levelButtons).Flex(shrink: 0),
            TextBox(keyword, setKeyword, "搜索 Tag 或日志关键词…")
                .MinWidth(180)
                .Flex(grow: 1, basis: 160)
                .AutomationName("搜索日志关键词"),
            !string.IsNullOrEmpty(keyword)
                ? Button("清除", () => setKeyword(""))
                    .SubtleButton()
                    .Flex(shrink: 0)
                    .AutomationName("清除搜索关键词")
                : null,
            ToggleButton(paused ? "已暂停" : "暂停", paused, setPaused)
                .Flex(shrink: 0)
                .AutomationName("暂停或恢复日志滚屏")
                .ToolTip("暂停日志列表刷新（后台采集与计时仍持续运行）"),
            Button(HStack(4, UiKit.Glyph("\uE74D", 12), TextBlock("清空")), onClearLogs)
                .SubtleButton()
                .IsEnabled(snap.TotalLogCount > 0)
                .Flex(shrink: 0)
                .AutomationName("清空当前设备日志缓存")
                .ToolTip("清空当前设备已缓冲的日志视图")) with
        {
            Wrap = FlexWrap.Wrap,
            ColumnGap = 8,
            RowGap = 8,
            AlignItems = FlexAlign.Center,
        };

        var columnHeader = Border(
            Grid(
                columns: [GridSize.Px(88), GridSize.Px(36), GridSize.Px(148), GridSize.Star()],
                rows: [GridSize.Auto],
                Caption("时间").Foreground(Theme.SecondaryText).Grid(column: 0),
                Caption("级别").Foreground(Theme.SecondaryText).HAlign(HorizontalAlignment.Center).Grid(column: 1),
                Caption("Tag").Foreground(Theme.SecondaryText).Grid(column: 2),
                Caption("日志消息").Foreground(Theme.SecondaryText).Grid(column: 3))
                .Set(g => g.ColumnSpacing = 8))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.DividerStroke, 1)
            .CornerRadius(4)
            .Padding(8, 4, 8, 4);

        Element listArea;
        if (filteredLogs.Count > 0)
        {
            listArea = Border(VirtualizedLogList.LogList(filteredLogs))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(0, 4, 0, 4)
                .HAlign(HorizontalAlignment.Stretch)
                .VAlign(VerticalAlignment.Stretch);
        }
        else if (snap.TotalLogCount == 0)
        {
            var hasDevice = snap.Devices.Count > 0;
            listArea = BuildEmptyBox(
                "\uE756",
                hasDevice ? "正在接收设备实时日志…" : "等待连接 Android 设备",
                hasDevice
                    ? "已连上设备并自动开始读取实时 logcat，有新输出会立即显示在这里；需要保存打包时点击底部「开始抓取」。"
                    : "通过 USB 或无线 ADB 连接设备后将立即自动读取实时日志流，无需等待点击抓取。",
                null);
        }
        else
        {
            listArea = BuildEmptyBox(
                "\uE721",
                "当前筛选条件下无匹配日志",
                $"当前过滤条件（级别：{level}" +
                (string.IsNullOrWhiteSpace(keyword) ? "" : $"，关键词：{keyword}") +
                $"），缓冲区共有 {snap.TotalLogCount:N0} 行日志。",
                Button("重置筛选条件", () => { setLevel("ALL"); setKeyword(""); })
                    .AccentButton()
                    .HAlign(HorizontalAlignment.Center));
        }

        return Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Star()],
            toolbar.Grid(row: 0),
            columnHeader.Grid(row: 1),
            listArea.Grid(row: 2))
            .Set(g => g.RowSpacing = 8);
    }

    private static Element BuildJobsView(IReadOnlyList<JobVm> jobs)
    {
        if (jobs.Count == 0)
        {
            return BuildEmptyBox(
                "\uE9D9",
                "暂无运行中的采集任务",
                "点击底部「开始抓取」后，系统会先探测设备权限（ADB / ROOT）并列出全部诊断采集任务的实时状态与字节数。",
                null);
        }

        var header = Border(
            Grid(
                columns: [GridSize.Star(), GridSize.Px(104), GridSize.Px(92), GridSize.Px(80), GridSize.Star()],
                rows: [GridSize.Auto],
                Caption("采集项").Foreground(Theme.SecondaryText).Grid(column: 0),
                Caption("状态").Foreground(Theme.SecondaryText).Grid(column: 1),
                Caption("体积").Foreground(Theme.SecondaryText).Grid(column: 2),
                Caption("耗时").Foreground(Theme.SecondaryText).Grid(column: 3),
                Caption("备注 / 异常").Foreground(Theme.SecondaryText).Grid(column: 4))
                .Set(g => g.ColumnSpacing = 8))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.DividerStroke, 1)
            .CornerRadius(4)
            .Padding(12, 8, 12, 8);

        var rows = jobs.Select(j =>
        {
            var (bg, fg) = j.Status switch
            {
                "Succeeded" => (Theme.SystemSuccessBackground, Theme.SystemSuccess),
                "Failed" => (Theme.SystemCriticalBackground, Theme.SystemCritical),
                _ => (Theme.SystemNeutralBackground, Theme.SecondaryText),
            };

            return Border(
                Grid(
                    columns: [GridSize.Star(), GridSize.Px(104), GridSize.Px(92), GridSize.Px(80), GridSize.Star()],
                    rows: [GridSize.Auto],
                    BodyStrong(j.JobId)
                        .FontFamily(UiKit.MonoFont)
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .ToolTip(j.JobId)
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    UiKit.Badge(j.Status, bg, fg)
                        .HAlign(HorizontalAlignment.Left)
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1),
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
                    .Set(g => g.ColumnSpacing = 8))
                .Background(Theme.LayerFill)
                .CornerRadius(4)
                .Padding(12, 8, 12, 8)
                .WithKey(j.JobId);
        }).ToArray<Element?>();

        return Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Auto, GridSize.Star()],
            header.Grid(row: 0),
            Border(ScrollView(VStack(4, rows)))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(8)
                .Grid(row: 1))
            .Set(g => g.RowSpacing = 8);
    }

    private static Element BuildMarkersView(IReadOnlyList<MarkerVm> markers, Action<string> onPreviewScreenshot)
    {
        if (markers.Count == 0)
        {
            return BuildEmptyBox(
                "\uE7C1",
                "尚未记录任何复现打点",
                "在抓取过程中复现到 Bug 的瞬间，随时按下 F9（或点击底部「打点 F9」），系统会自动记录时间轴节点并截取高清真机画面。",
                null);
        }

        var cards = markers.Select((m, idx) =>
        {
            var elapsed = CaptureFormat.Elapsed((int)Math.Max(0, m.ElapsedMs / 1000));
            var hasShot = !string.IsNullOrWhiteSpace(m.ScreenshotPath) && File.Exists(m.ScreenshotPath);

            return Border(
                Grid(
                    columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    UiKit.Badge($"#{idx + 1} · {elapsed}", Theme.SystemAttentionBackground, Theme.SystemAttention)
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 0),
                    VStack(4,
                        BodyStrong(m.Label),
                        Caption($"记录时间：{m.Timestamp:HH:mm:ss.fff}" +
                                (hasShot ? $" · 截图：{Path.GetFileName(m.ScreenshotPath)}" : " · 无截图"))
                            .Foreground(Theme.SecondaryText)
                            .TextTrimming(TextTrimming.CharacterEllipsis)
                            .ToolTip(m.ScreenshotPath ?? ""))
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1),
                    (hasShot
                        ? Button(HStack(4, UiKit.Glyph("\uE722", 12), TextBlock("查看截图")),
                            () => onPreviewScreenshot(m.ScreenshotPath!))
                            .SubtleButton()
                            .AutomationName($"查看打点 {idx + 1} 的截图")
                        : Empty())
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 2))
                    .Set(g => g.ColumnSpacing = 12))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(12)
                .WithKey($"{idx}_{m.ElapsedMs}");
        }).ToArray<Element?>();

        return Border(ScrollView(VStack(8, cards)))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(8);
    }

    private static Element BuildEmptyBox(string glyph, string title, string subtitle, Element? action) =>
        Border(
            VStack(12,
                UiKit.Glyph(glyph, 28).Foreground(Theme.SecondaryText).HAlign(HorizontalAlignment.Center),
                BodyStrong(title).HAlign(HorizontalAlignment.Center),
                Caption(subtitle)
                    .Foreground(Theme.SecondaryText)
                    .TextAlignment(TextAlignment.Center)
                    .TextWrapping(TextWrapping.WrapWholeWords)
                    .MaxWidth(440),
                action)
                .Center()
                .Padding(24))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8);
}
