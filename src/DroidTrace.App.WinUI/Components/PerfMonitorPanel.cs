using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.Components;

/// <summary>实时帧率 (FPS) 与处理器/显卡/内存 (CPU / GPU / DDR) 频率监控面板（四宫格折线图）。</summary>
public static class PerfMonitorPanel
{
    private const double ChartWidth = 430;
    private const double ChartHeight = 148;
    private const int MaxPoints = 100; // 200ms 一点，约 20 秒窗口
    private const double DefaultFpsAxisMax = 120; // FPS 无硬件上限字段，默认按 120Hz 量程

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

        var kpiCards = Grid(
            columns: [GridSize.Star(), GridSize.Star(), GridSize.Star(), GridSize.Star()],
            rows: [GridSize.Auto],
            BuildFpsCard(perf.UsingRoot, latest, stats).Grid(column: 0),
            BuildCpuCard(latest).Grid(column: 1),
            BuildGpuCard(perf.UsingRoot, latest, stats).Grid(column: 2),
            BuildDdrCard(perf.UsingRoot, latest, stats).Grid(column: 3))
            .Set(g => g.ColumnSpacing = 8);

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

            // 分度取「机型实际频率挡位」：CPU 用 available_frequencies；GPU/DDR 无挡位时用 0 + 机型最大。
            var cpuTicks = BuildTicks(
                window.SelectMany(s => s.CpuClusters).SelectMany(c => c.AvailableMhz ?? Array.Empty<int>()).Select(v => (double)v),
                window.SelectMany(s => s.CpuClusters).Select(c => (double)c.MaxMhz));
            var gpuTicks = BuildTicks(
                window.SelectMany(s => s.GpuAvailableMhz ?? Array.Empty<int>()).Select(v => (double)v),
                window.Select(s => (double)(s.GpuMaxMhz ?? 0)));
            var ddrTicks = BuildTicks(
                window.SelectMany(s => s.DdrAvailableMhz is { Count: > 0 }
                        ? s.DdrAvailableMhz.Select(v => (double)v)
                        : new[] { s.DdrValue ?? 0 })
                    .Concat(window.Select(s => s.DdrMaxValue ?? 0)),
                window.Select(s => s.DdrMaxValue ?? 0));

            var fpsObserved = window.Select(s => s.Fps ?? 0).DefaultIfEmpty(0).Max();
            var fpsTicks = new List<double>
            {
                0,
                DefaultFpsAxisMax * 0.25,
                DefaultFpsAxisMax * 0.5,
                DefaultFpsAxisMax * 0.75,
                DefaultFpsAxisMax,
            };
            if (fpsObserved > DefaultFpsAxisMax)
                fpsTicks.Add(Math.Round(fpsObserved));

            var fpsCard = BuildChartCard(
                "帧率 (FPS)", latest?.Fps is { } f ? $"{f:F1} fps" : "—", "fps", window,
                new List<LineSeries> { new("FPS", s => s.Fps, FpsColor) }, fpsTicks, "帧率折线图");

            var cpuCard = BuildChartCard(
                "CPU 频率", cpuAvg is { } ca ? $"均 {ca} MHz" : "—", "MHz", window,
                BuildCpuSeries(window), cpuTicks, "CPU 频率折线图");

            var gpuCard = BuildChartCard(
                "GPU 频率", latest?.GpuMhz is { } gm ? $"{gm} MHz" : "—", "MHz", window,
                new List<LineSeries> { new("GPU", s => s.GpuMhz is { } v ? v : null, GpuColor) }, gpuTicks, "GPU 频率折线图");

            var ddrCard = BuildChartCard(
                "DDR 频率 / 带宽", latest?.DdrValue is { } dv ? $"{dv:0.#} {ddrUnit}" : "—", ddrUnit, window,
                new List<LineSeries> { new("DDR", s => s.DdrValue, DdrColor) }, ddrTicks, "DDR 折线图");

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
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Star()],
            kpiCards.Grid(row: 0),
            toolbar.Grid(row: 1),
            body.Grid(row: 2))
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
        IReadOnlyList<double> ticks,
        string automationName)
    {
        const double padL = 42, padR = 10, padT = 8, padB = 12;
        var plotW = ChartWidth - padL - padR;
        var plotH = ChartHeight - padT - padB;

        if (ticks.Count == 0)
            ticks = new[] { 0d, 1d };

        var children = new List<Element>();
        var gridBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(36, 128, 128, 128));

        var tickCount = ticks.Count;
        for (var k = 0; k < tickCount; k++)
        {
            // 横线等间距：位于 k/(n-1) 高度，标签取对应挡位值。
            var frac = tickCount > 1 ? k / (double)(tickCount - 1) : 0;
            var gy = padT + plotH * (1 - frac);
            var tick = ticks[k];
            children.Add(Rectangle()
                .Set(r => r.Fill = gridBrush)
                .Width(plotW)
                .Height(1)
                .Canvas(padL, gy));
            children.Add(Caption($"{tick:0}")
                .Foreground(Theme.TertiaryText)
                .Canvas(2, Math.Max(0, gy - 8)));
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
                var y = padT + plotH * (1 - ValueToFraction(v.Value, ticks));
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

    /// <summary>优先使用机型真实挡位（整数）；无挡位时退化为 0 + 机型最大值；最多保留 6 条刻度。</summary>
    private static double[] BuildTicks(IEnumerable<double> levels, IEnumerable<double> fallbackMaxes)
    {
        var values = levels
            .Where(v => v > 0)
            .Select(v => Math.Round(v))
            .Distinct()
            .OrderBy(v => v)
            .ToList();

        if (values.Count == 0)
        {
            var max = fallbackMaxes.DefaultIfEmpty(0).Max();
            if (max > 0)
                values.Add(Math.Round(max));
        }

        if (values.Count == 0)
            return new[] { 0d, 100d };

        if (values[0] != 0)
            values.Insert(0, 0);

        return Downsample(values, 6);
    }

    private static double[] Downsample(IReadOnlyList<double> values, int maxCount)
    {
        if (values.Count <= maxCount)
            return values.ToArray();

        var result = new List<double>(maxCount);
        for (var k = 0; k < maxCount; k++)
        {
            var index = (int)Math.Round(k * (values.Count - 1.0) / (maxCount - 1));
            var v = values[index];
            if (result.Count == 0 || result[^1] != v)
                result.Add(v);
        }
        return result.ToArray();
    }

    /// <summary>按挡位索引把数值映射为 0..1 的高度：命中挡位点落在对应横线上，介于两挡位之间则按比例插值。</summary>
    private static double ValueToFraction(double value, IReadOnlyList<double> ticks)
    {
        var n = ticks.Count;
        if (n <= 1)
            return 0;
        if (value <= ticks[0])
            return 0;
        if (value >= ticks[^1])
            return 1;

        for (var k = 0; k < n - 1; k++)
        {
            var a = ticks[k];
            var b = ticks[k + 1];
            if (value >= a && value <= b)
            {
                var inner = b > a ? (value - a) / (b - a) : 0;
                return (k + inner) / (n - 1);
            }
        }
        return 1;
    }
}
