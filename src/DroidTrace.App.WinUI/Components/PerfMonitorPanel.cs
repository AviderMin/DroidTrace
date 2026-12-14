using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Components;

/// <summary>实时帧率 (FPS) 与处理器/显卡/内存 (CPU / GPU / DDR) 频率监控面板。</summary>
public static class PerfMonitorPanel
{
    public static Element Render(
        bool hasDevice,
        PerfSnapshotVm perf,
        bool paused,
        Action<bool> setPaused,
        Action onClear)
    {
        var latest = perf.Latest;
        var stats = perf.Stats;

        var kpiCards = Grid(
            columns: [GridSize.Star(), GridSize.Star(), GridSize.Star(), GridSize.Star()],
            rows: [GridSize.Auto],
            BuildFpsCard(perf.UsingRoot, latest, stats).Grid(column: 0),
            BuildCpuCard(latest).Grid(column: 1),
            BuildGpuCard(perf.UsingRoot, latest, stats).Grid(column: 2),
            BuildDdrCard(perf.UsingRoot, latest, stats).Grid(column: 3))
            .Set(g => g.ColumnSpacing = 8);

        var modeBadge = perf.UsingRoot
            ? UiKit.StatusPill("\uE72E", "ROOT 完整采样 · 1 Hz", Theme.SystemSuccessBackground, Theme.SystemSuccess)
            : UiKit.StatusPill("\uE8C9", "ADB 降级采样 · 1 Hz", Theme.SystemCautionBackground, Theme.SystemCaution);

        var toolbar = Grid(
            columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            modeBadge.VAlign(VerticalAlignment.Center).Grid(column: 0),
            UiKit.TabularText(
                Caption($"当前缓冲 {perf.Samples.Count} 条（最近 600 秒）")
                    .Foreground(Theme.SecondaryText))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1),
            ToggleButton(paused ? "已暂停" : "暂停", paused, setPaused)
                .AutomationName("暂停或恢复性能监控")
                .ToolTip("暂停界面刷新（后台仍持续采集性能数据）")
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 2),
            Button(HStack(4, UiKit.Glyph("\uE74D", 12), TextBlock("清空")), onClear)
                .SubtleButton()
                .IsEnabled(perf.Samples.Count > 0)
                .AutomationName("清空性能采样记录")
                .ToolTip("清空当前设备缓冲的性能采样历史")
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 3))
            .Set(g => g.ColumnSpacing = 8);

        var columnHeader = Border(
            Grid(
                columns: [GridSize.Px(84), GridSize.Px(68), GridSize.Star(), GridSize.Px(104), GridSize.Px(112)],
                rows: [GridSize.Auto],
                Caption("时间").Foreground(Theme.SecondaryText).Grid(column: 0),
                Caption("帧率").Foreground(Theme.SecondaryText).Grid(column: 1),
                Caption("CPU 集群 (MHz)").Foreground(Theme.SecondaryText).Grid(column: 2),
                Caption("GPU").Foreground(Theme.SecondaryText).Grid(column: 3),
                Caption("DDR").Foreground(Theme.SecondaryText).Grid(column: 4))
                .Set(g => g.ColumnSpacing = 8))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.DividerStroke, 1)
            .CornerRadius(4)
            .Padding(8, 4, 8, 4);

        Element historyArea;
        if (perf.Samples.Count > 0)
        {
            var rows = perf.Samples;
            historyArea = Border(
                VirtualList(
                    itemCount: rows.Count,
                    renderItem: i =>
                    {
                        var rev = rows.Count - 1 - i;
                        return rev >= 0 && rev < rows.Count ? BuildHistoryRow(rows[rev]) : Empty();
                    },
                    getItemKey: i =>
                    {
                        var rev = rows.Count - 1 - i;
                        return rev >= 0 && rev < rows.Count ? rows[rev].Seq.ToString() : i.ToString();
                    },
                    itemHeight: 28,
                    spacing: 2)
                    .HAlign(HorizontalAlignment.Stretch)
                    .VAlign(VerticalAlignment.Stretch))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8)
                .Padding(0, 4, 0, 4)
                .HAlign(HorizontalAlignment.Stretch)
                .VAlign(VerticalAlignment.Stretch);
        }
        else
        {
            historyArea = Border(
                VStack(12,
                    UiKit.Glyph("\uE9D9", 28).Foreground(Theme.SecondaryText).HAlign(HorizontalAlignment.Center),
                    BodyStrong(hasDevice ? "正在采样 FPS 与芯片频率…" : "等待连接 Android 设备")
                        .HAlign(HorizontalAlignment.Center),
                    Caption(hasDevice
                            ? "设备连上后每 1 秒自动采样 FPS / CPU / GPU / DDR；点击「开始抓取」时同步落盘为 perf/perf_metrics.csv。"
                            : "通过 USB 或无线 ADB 连接设备后将自动开始实时性能监控。")
                        .Foreground(Theme.SecondaryText)
                        .TextAlignment(TextAlignment.Center)
                        .TextWrapping(TextWrapping.WrapWholeWords)
                        .MaxWidth(440))
                    .Center()
                    .Padding(24))
                .Background(Theme.LayerFill)
                .WithBorder(Theme.SurfaceStroke, 1)
                .CornerRadius(8);
        }

        return Grid(
            columns: [GridSize.Star()],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Auto, GridSize.Star()],
            kpiCards.Grid(row: 0),
            toolbar.Grid(row: 1),
            columnHeader.Grid(row: 2),
            historyArea.Grid(row: 3))
            .Set(g => g.RowSpacing = 8);
    }

    private static Element BuildFpsCard(bool usingRoot, PerfSample? latest, PerfStats stats)
    {
        var main = latest?.Fps is { } fps ? $"{fps:F1} fps" : "—";
        var detail = stats.AvgFps.HasValue
            ? $"均值 {stats.AvgFps:F1} · 最低 {stats.MinFps:F1}"
            : usingRoot ? "息屏或无活跃帧刷新" : "需 ROOT 读取硬件帧率";
        var badge = latest?.FpsSource ?? (usingRoot ? "drm_fps" : "需 ROOT");

        return BuildKpiCard(
            "帧率 (FPS)",
            "\uE7F4",
            main,
            detail,
            badge,
            latest?.Fps.HasValue == true ? Theme.SystemSuccess : Theme.SecondaryText);
    }

    private static Element BuildCpuCard(PerfSample? latest)
    {
        Element body;
        if (latest is null || latest.CpuClusters.Count == 0)
        {
            body = VStack(4,
                Subtitle("—").Foreground(Theme.SecondaryText),
                Caption("等待 CPU 节点采样…").Foreground(Theme.TertiaryText));
        }
        else
        {
            var rows = latest.CpuClusters.Select(c =>
            {
                var pct = c.MaxMhz > 0 ? Math.Clamp(c.CurrentMhz * 100.0 / c.MaxMhz, 0, 100) : 0;
                return VStack(2,
                    Grid(
                        columns: [GridSize.Auto, GridSize.Star()],
                        rows: [GridSize.Auto],
                        Caption(c.Label)
                            .SemiBold()
                            .FontFamily(UiKit.MonoFont)
                            .Foreground(Theme.PrimaryText)
                            .Grid(column: 0),
                        UiKit.TabularText(
                            Caption($"{c.CurrentMhz}/{c.MaxMhz} MHz")
                                .FontFamily(UiKit.MonoFont)
                                .Foreground(Theme.SecondaryText))
                            .HAlign(HorizontalAlignment.Right)
                            .Grid(column: 1))
                        .Set(g => g.ColumnSpacing = 6),
                    Progress(pct)
                        .HAlign(HorizontalAlignment.Stretch)
                        .MinHeight(4)
                        .Height(4));
            }).ToArray<Element?>();

            body = VStack(4, rows);
        }

        return Border(
            VStack(6,
                HStack(6,
                    UiKit.Glyph("\uE950", 12).Foreground(Theme.AccentText).VAlign(VerticalAlignment.Center),
                    Caption("CPU 频率").SemiBold().Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center)),
                body))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12, 10, 12, 10);
    }

    private static Element BuildGpuCard(bool usingRoot, PerfSample? latest, PerfStats stats)
    {
        var main = latest?.GpuMhz is { } mhz ? $"{mhz} MHz" : "—";
        string detail;
        if (latest?.GpuMhz is not null)
        {
            var busyPart = latest.GpuBusyPercent is { } b ? $"负载 {b}%" : null;
            var maxPart = latest.GpuMaxMhz is { } mx ? $"上限 {mx} MHz" : null;
            var avgPart = stats.PeakGpuMhz is { } pk ? $"峰值 {pk} MHz" : null;
            detail = string.Join(" · ", new[] { busyPart, maxPart ?? avgPart }.Where(s => s is not null));
            if (string.IsNullOrEmpty(detail))
                detail = "正在采样";
        }
        else
        {
            detail = usingRoot ? "未检测到 GPU 频率节点" : "需 ROOT 读取 kgsl / devfreq";
        }

        return BuildKpiCard(
            "GPU 频率",
            "\uE7FC",
            main,
            detail,
            latest?.GpuSource ?? (usingRoot ? "gpu" : "需 ROOT"),
            latest?.GpuMhz.HasValue == true ? Theme.PrimaryText : Theme.SecondaryText);
    }

    private static Element BuildDdrCard(bool usingRoot, PerfSample? latest, PerfStats stats)
    {
        var unit = latest?.DdrUnit ?? stats.DdrUnit ?? "MHz";
        var main = latest?.DdrValue is { } ddr ? $"{ddr:0.#} {unit}" : "—";
        var detail = stats.AvgDdr.HasValue
            ? $"均值 {stats.AvgDdr:0.#} · 峰值 {stats.PeakDdr:0.#} {unit}"
            : usingRoot ? "未检测到 DDR 节点" : "需 ROOT 读取 DDR 节点";

        return BuildKpiCard(
            "DDR 频率 / 带宽",
            "\uE964",
            main,
            detail,
            latest?.DdrSource ?? (usingRoot ? "ddr" : "需 ROOT"),
            latest?.DdrValue.HasValue == true ? Theme.PrimaryText : Theme.SecondaryText);
    }

    private static Element BuildKpiCard(
        string title,
        string glyph,
        string mainValue,
        string detail,
        string sourceTag,
        ThemeRef valueColor) =>
        Border(
            VStack(6,
                Grid(
                    columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto],
                    rows: [GridSize.Auto],
                    UiKit.Glyph(glyph, 12).Foreground(Theme.AccentText).VAlign(VerticalAlignment.Center).Grid(column: 0),
                    Caption(title).SemiBold().Foreground(Theme.SecondaryText).VAlign(VerticalAlignment.Center).Grid(column: 1),
                    Border(Caption(sourceTag).Foreground(Theme.SecondaryText).FontFamily(UiKit.MonoFont))
                        .Background(Theme.SystemNeutralBackground)
                        .CornerRadius(4)
                        .Padding(6, 1, 6, 1)
                        .Grid(column: 2))
                    .Set(g => g.ColumnSpacing = 6),
                UiKit.TabularText(
                    Subtitle(mainValue)
                        .Foreground(valueColor)
                        .FontFamily(UiKit.MonoFont)
                        .TextTrimming(TextTrimming.CharacterEllipsis)),
                UiKit.TabularText(
                    Caption(detail)
                        .Foreground(Theme.SecondaryText)
                        .TextTrimming(TextTrimming.CharacterEllipsis))))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(12, 10, 12, 10);

    private static Element BuildHistoryRow(PerfSample s)
    {
        var timeText = s.Timestamp.ToString("HH:mm:ss");
        var fpsText = s.Fps is { } f ? $"{f:F1}" : "—";
        var cpuText = s.CpuClusters.Count > 0
            ? string.Join(" · ", s.CpuClusters.Select(c => $"{c.Label}:{c.CurrentMhz}"))
            : "—";
        var gpuText = s.GpuMhz is { } g
            ? (s.GpuBusyPercent is { } b ? $"{g} ({b}%)" : $"{g} MHz")
            : "—";
        var ddrText = s.DdrValue is { } d
            ? $"{d:0.#} {s.DdrUnit ?? string.Empty}".TrimEnd()
            : "—";

        var rowGrid = Grid(
            columns: [GridSize.Px(84), GridSize.Px(68), GridSize.Star(), GridSize.Px(104), GridSize.Px(112)],
            rows: [GridSize.Auto],
            UiKit.TabularText(Caption(timeText).Foreground(Theme.SecondaryText).FontFamily(UiKit.MonoFont))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            UiKit.TabularText(Caption(fpsText).SemiBold().Foreground(s.Fps.HasValue ? Theme.SystemSuccess : Theme.SecondaryText).FontFamily(UiKit.MonoFont))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 1),
            UiKit.TabularText(Caption(cpuText).FontFamily(UiKit.MonoFont).TextTrimming(TextTrimming.CharacterEllipsis))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 2),
            UiKit.TabularText(Caption(gpuText).Foreground(Theme.PrimaryText).FontFamily(UiKit.MonoFont))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 3),
            UiKit.TabularText(Caption(ddrText).Foreground(Theme.PrimaryText).FontFamily(UiKit.MonoFont))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 4))
            .Set(g => g.ColumnSpacing = 8);

        return Border(rowGrid)
            .CornerRadius(4)
            .Padding(8, 4, 8, 4)
            .Height(28);
    }
}
