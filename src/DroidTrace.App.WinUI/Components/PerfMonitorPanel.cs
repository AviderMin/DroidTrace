using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Components;

/// <summary>实时帧率 (FPS) 与处理器/显卡/内存 (CPU / GPU / DDR) 频率监控面板（四宫格折线图）。</summary>
public static class PerfMonitorPanel
{
    private const double ChartWidth = 430;
    private const double ChartHeight = 148;
    private const int MaxPoints = 100; // 200ms 一点，约 20 秒窗口

    private static readonly Windows.UI.Color[] ClusterPalette =
    [
        Windows.UI.Color.FromArgb(255, 0x4C, 0x8D, 0xFF),
        Windows.UI.Color.FromArgb(255, 0xD9, 0x5B, 0xA6),
        Windows.UI.Color.FromArgb(255, 0x3D, 0xC8, 0xD4),
        Windows.UI.Color.FromArgb(255, 0x9B, 0x7C, 0xFF),
        Windows.UI.Color.FromArgb(255, 0xE8, 0xA3, 0x3D),
        Windows.UI.Color.FromArgb(255, 0x46, 0xC9, 0x3A),
    ];

    private static readonly Windows.UI.Color FpsColor = Windows.UI.Color.FromArgb(255, 0x9B, 0x7C, 0xFF);
    private static readonly Windows.UI.Color GpuColor = Windows.UI.Color.FromArgb(255, 0xE8, 0xA3, 0x3D);
    private static readonly Windows.UI.Color DdrColor = Windows.UI.Color.FromArgb(255, 0x46, 0xC9, 0x3A);

    /// <summary>折线图的一条序列：取值器把采样点映射为数值（null 表示断点）。</summary>
    private sealed record LineSeries(string Label, Func<PerfSample, double?> Value, Windows.UI.Color Color);

    public static Element Render(
        bool hasDevice,
        PerfSnapshotVm perf,
        bool paused,
        Action<bool> setPaused,
        Action onClear)
    {
        var latest = perf.Latest;
        var stats = perf.Stats;

        var modeBadge = perf.UsingRoot
            ? UiKit.StatusPill("\uE72E", "ROOT 完整采样 · 5 Hz (200ms)", Theme.SystemSuccessBackground, Theme.SystemSuccess)
            : UiKit.StatusPill("\uE8C9", "ADB 降级采样 · 5 Hz (200ms)", Theme.SystemCautionBackground, Theme.SystemCaution);

        var bufferSeconds = perf.Samples.Count * 0.2;
        var toolbar = Grid(
            columns: [GridSize.Auto, GridSize.Star(), GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            modeBadge.VAlign(VerticalAlignment.Center).Grid(column: 0),
            UiKit.TabularText(
                Caption($"当前缓冲 {perf.Samples.Count} 点（约 {bufferSeconds:0.#} 秒）")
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

        Element body;
        if (perf.Samples.Count > 0)
        {
            var all = perf.Samples;
            var window = all.Count > MaxPoints
                ? all.Skip(all.Count - MaxPoints).ToArray()
                : all;

            var ddrUnit = latest?.DdrUnit ?? stats.DdrUnit ?? "MHz";
            var cpuAvg = latest is { CpuClusters.Count: > 0 }
                ? (int)Math.Round(latest.CpuClusters.Average(c => c.CurrentMhz))
                : (int?)null;

            var fpsCard = BuildChartCard(
                "帧率 (FPS)", latest?.Fps is { } f ? $"{f:F1} fps" : "—", "fps", window,
                new List<LineSeries> { new("FPS", s => s.Fps, FpsColor) }, "帧率折线图");

            var cpuCard = BuildChartCard(
                "CPU 频率", cpuAvg is { } ca ? $"均 {ca} MHz" : "—", "MHz", window,
                BuildCpuSeries(window), "CPU 频率折线图");

            var gpuCard = BuildChartCard(
                "GPU 频率", latest?.GpuMhz is { } gm ? $"{gm} MHz" : "—", "MHz", window,
                new List<LineSeries> { new("GPU", s => s.GpuMhz is { } v ? v : null, GpuColor) }, "GPU 频率折线图");

            var ddrCard = BuildChartCard(
                "DDR 频率 / 带宽", latest?.DdrValue is { } dv ? $"{dv:0.#} {ddrUnit}" : "—", ddrUnit, window,
                new List<LineSeries> { new("DDR", s => s.DdrValue, DdrColor) }, "DDR 折线图");

            var row1 = Grid(
                columns: [GridSize.Star(), GridSize.Star()],
                rows: [GridSize.Auto],
                fpsCard.Grid(column: 0),
                cpuCard.Grid(column: 1))
                .Set(g => g.ColumnSpacing = 8);

            var row2 = Grid(
                columns: [GridSize.Star(), GridSize.Star()],
                rows: [GridSize.Auto],
                gpuCard.Grid(column: 0),
                ddrCard.Grid(column: 1))
                .Set(g => g.ColumnSpacing = 8);

            body = ScrollView(
                VStack(8, row1, row2).HAlign(HorizontalAlignment.Stretch))
                .HAlign(HorizontalAlignment.Stretch)
                .VAlign(VerticalAlignment.Stretch);
        }
        else
        {
            body = Border(
                VStack(12,
                    UiKit.Glyph("\uE9D9", 28).Foreground(Theme.SecondaryText).HAlign(HorizontalAlignment.Center),
                    BodyStrong(hasDevice ? "正在采样 FPS 与芯片频率…" : "等待连接 Android 设备")
                        .HAlign(HorizontalAlignment.Center),
                    Caption(hasDevice
                            ? "设备连上后每 200ms 自动采样 FPS / CPU / GPU / DDR；点击「开始抓取」时同步落盘为 perf/perf_metrics.csv。"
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
            rows: [GridSize.Auto, GridSize.Star()],
            toolbar.Grid(row: 0),
            body.Grid(row: 1))
            .Set(g => g.RowSpacing = 8);
    }

    private static List<LineSeries> BuildCpuSeries(IReadOnlyList<PerfSample> window)
    {
        var labels = new List<string>();
        foreach (var s in window)
            foreach (var c in s.CpuClusters)
                if (!labels.Contains(c.Label))
                    labels.Add(c.Label);

        var series = new List<LineSeries>(labels.Count);
        for (var idx = 0; idx < labels.Count; idx++)
        {
            var label = labels[idx];
            var color = ClusterPalette[idx % ClusterPalette.Length];
            series.Add(new LineSeries(label, s =>
            {
                foreach (var c in s.CpuClusters)
                    if (c.Label == label)
                        return c.CurrentMhz;
                return null;
            }, color));
        }
        return series;
    }

    /// <summary>用 Canvas + Line 自绘折线图卡片（网格线 + 图例 + 最新值）。</summary>
    private static Element BuildChartCard(
        string title,
        string latestText,
        string unit,
        IReadOnlyList<PerfSample> window,
        IReadOnlyList<LineSeries> series,
        string automationName)
    {
        const double padL = 42, padR = 10, padT = 8, padB = 12;
        var plotW = ChartWidth - padL - padR;
        var plotH = ChartHeight - padT - padB;

        var max = 1.0;
        foreach (var s in series)
            foreach (var s2 in window)
                if (s.Value(s2) is { } v && v > max)
                    max = v;
        max = NiceMax(max);

        var children = new List<Element>();
        var gridBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(36, 128, 128, 128));

        for (var k = 0; k <= 4; k++)
        {
            var frac = k / 4.0;
            var gy = padT + plotH * (1 - frac);
            children.Add(Rectangle()
                .Set(r => r.Fill = gridBrush)
                .Width(plotW)
                .Height(1)
                .Canvas(padL, gy));
            children.Add(Caption($"{max * frac:0.#}")
                .Foreground(Theme.TertiaryText)
                .Canvas(2, gy - 8));
        }

        var n = window.Count;
        var xStep = n > 1 ? plotW / (n - 1) : 0;
        foreach (var s in series)
        {
            var brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(s.Color);
            double? prevX = null, prevY = null;
            for (var i = 0; i < n; i++)
            {
                var v = s.Value(window[i]);
                if (v is null)
                {
                    prevX = null;
                    prevY = null;
                    continue;
                }
                var x = padL + i * xStep;
                var y = padT + plotH * (1 - Math.Clamp(v.Value / max, 0, 1));
                if (prevX is { } lx && prevY is { } ly)
                {
                    children.Add(Line(lx, ly, x, y).Set(l =>
                    {
                        l.Stroke = brush;
                        l.StrokeThickness = 1.6;
                    }));
                }
                prevX = x;
                prevY = y;
            }
        }

        var legendItems = new List<Element>();
        foreach (var s in series)
        {
            legendItems.Add(Rectangle()
                .Set(r => r.Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(s.Color))
                .Width(10)
                .Height(10));
            legendItems.Add(Caption(s.Label).Foreground(Theme.SecondaryText));
        }

        var header = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            HStack(6,
                Caption(title).SemiBold().Foreground(Theme.PrimaryText),
                UiKit.TabularText(Caption(latestText).Foreground(Theme.AccentText).FontFamily(UiKit.MonoFont)))
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            UiKit.TabularText(Caption(unit).Foreground(Theme.SecondaryText).FontFamily(UiKit.MonoFont))
                .Grid(column: 1))
            .Set(g => g.ColumnSpacing = 8);

        return Border(
            VStack(4,
                header,
                HStack(8, legendItems.ToArray<Element?>()),
                Canvas(children.ToArray())
                    .Width(ChartWidth)
                    .Height(ChartHeight)
                    .HAlign(HorizontalAlignment.Center)))
            .Background(Theme.LayerFill)
            .WithBorder(Theme.SurfaceStroke, 1)
            .CornerRadius(8)
            .Padding(10, 8, 10, 8)
            .AutomationName(automationName);
    }

    private static double NiceMax(double raw)
    {
        if (raw <= 0)
            return 1;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var norm = raw / mag;
        var nice = norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10;
        return nice * mag;
    }
}
