using System.Text;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Core.Packager;

/// <summary>设备与 ROM 基础信息。</summary>
public sealed record DeviceSummary(
    string Model,
    string Manufacturer,
    string AndroidVersion,
    int SdkInt,
    string RomBuild,
    string KernelVersion,
    string SerialNo,
    string? Connection = null,
    string? Endpoint = null);

/// <summary>生成 summary.md 所需的全部输入。</summary>
public sealed record CaptureSummary
{
    public required string Title { get; init; }
    public required CaptureMode Mode { get; init; }
    public required DeviceSummary Device { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset StoppedAt { get; init; }
    public string? UserNote { get; init; }
    public IReadOnlyList<TimelineMarker> Markers { get; init; } = Array.Empty<TimelineMarker>();
    public int AnomalyCount { get; init; }
    public IReadOnlyList<string> DetectedCrashes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Files { get; init; } = Array.Empty<string>();
    public IReadOnlyList<JobResult> JobResults { get; init; } = Array.Empty<JobResult>();
    public PerfStats? PerfStats { get; init; }
}

/// <summary>人类可读的 summary.md 生成器。</summary>
public static class SummaryBuilder
{
    public static string Build(CaptureSummary s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var sb = new StringBuilder();
        sb.AppendLine($"# {Inline(s.Title)}");
        sb.AppendLine();
        sb.AppendLine($"> DroidTrace 诊断报告 · 抓取模式 **{s.Mode.Badge()}**");
        sb.AppendLine();

        sb.AppendLine("## 设备信息");
        sb.AppendLine();
        sb.AppendLine("| 项 | 值 |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| 机型 | {Cell(s.Device.Manufacturer)} {Cell(s.Device.Model)} |");
        sb.AppendLine($"| Android 版本 | {Cell(s.Device.AndroidVersion)} (SDK {s.Device.SdkInt}) |");
        sb.AppendLine($"| ROM / Build | {Cell(s.Device.RomBuild)} |");
        sb.AppendLine($"| 内核 | {Cell(s.Device.KernelVersion)} |");
        sb.AppendLine($"| 序列号 | {Cell(s.Device.SerialNo)} |");
        if (!string.IsNullOrWhiteSpace(s.Device.Connection))
            sb.AppendLine($"| 连接方式 | {Cell(s.Device.Connection)} |");
        if (!string.IsNullOrWhiteSpace(s.Device.Endpoint))
            sb.AppendLine($"| 连接端点 | {Cell(s.Device.Endpoint)} |");
        sb.AppendLine();

        sb.AppendLine("## 抓取时间轴");
        sb.AppendLine();
        sb.AppendLine($"- 开始：{s.StartedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"- 结束：{s.StoppedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"- 时长：{(s.StoppedAt - s.StartedAt).TotalSeconds:F1}s");
        if (!string.IsNullOrWhiteSpace(s.UserNote))
            sb.AppendLine($"- 用户备注：{Inline(s.UserNote)}");
        sb.AppendLine();

        AppendJobStatusTable(sb, s.JobResults);
        AppendPerfStats(sb, s.PerfStats);

        sb.AppendLine("## 复现打点 (Timeline Markers)");
        sb.AppendLine();
        if (s.Markers.Count == 0)
        {
            sb.AppendLine("_本次未打点。_");
        }
        else
        {
            foreach (var m in s.Markers.OrderBy(m => m.Elapsed))
            {
                var stamp = m.Elapsed.ToString(@"mm\:ss");
                var shot = m.ScreenshotPath is null ? string.Empty : $"（截图：{Inline(m.ScreenshotPath)}）";
                sb.AppendLine($"- `{stamp}` {Inline(m.Label)}{shot}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 自动检测到的异常");
        sb.AppendLine();
        sb.AppendLine($"- 异常命中总数：{s.AnomalyCount}");
        if (s.DetectedCrashes.Count > 0)
        {
            sb.AppendLine("- 崩溃摘要：");
            foreach (var crash in s.DetectedCrashes.Take(20))
                sb.AppendLine($"  - `{Inline(crash)}`");
        }
        sb.AppendLine();

        sb.AppendLine("## 归档内容");
        sb.AppendLine();
        foreach (var file in s.Files.OrderBy(f => f))
            sb.AppendLine($"- `{Inline(file)}`");

        return sb.ToString();
    }

    private static void AppendJobStatusTable(StringBuilder sb, IReadOnlyList<JobResult> jobs)
    {
        if (jobs.Count == 0)
            return;

        sb.AppendLine("## 采集项执行状态");
        sb.AppendLine();
        sb.AppendLine("| 采集项 | 状态 | 字节 | 耗时(ms) | 错误 |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var job in jobs.OrderBy(j => j.JobId))
        {
            var error = Cell(job.ErrorMessage);
            if (error.Length > 80) error = error[..80] + "…";
            sb.AppendLine($"| {Cell(job.JobId)} | {Cell(job.Status.ToString())} | {job.BytesWritten} | {job.DurationMs} | {error} |");
        }
        sb.AppendLine();
    }

    private static void AppendPerfStats(StringBuilder sb, PerfStats? stats)
    {
        if (stats is null || stats.SampleCount <= 0)
            return;

        sb.AppendLine("## 性能采样摘要（FPS / CPU / GPU / DDR）");
        sb.AppendLine();
        sb.AppendLine($"- 采样点数：{stats.SampleCount}");
        sb.AppendLine(stats.AvgFps.HasValue
            ? $"- 帧率 (FPS)：均值 {stats.AvgFps:F1} · 最低 {stats.MinFps:F1} · 最高 {stats.MaxFps:F1}"
            : "- 帧率 (FPS)：—（无活跃帧刷新或缺少权限）");
        sb.AppendLine(stats.AvgGpuMhz.HasValue
            ? $"- GPU 频率：均值 {stats.AvgGpuMhz} MHz · 峰值 {stats.PeakGpuMhz} MHz"
            : "- GPU 频率：—");
        sb.AppendLine(stats.AvgDdr.HasValue
            ? $"- DDR：均值 {stats.AvgDdr:0.#} {stats.DdrUnit ?? string.Empty} · 峰值 {stats.PeakDdr:0.#} {stats.DdrUnit ?? string.Empty}".TrimEnd()
            : "- DDR：—");
        sb.AppendLine();

        if (stats.CpuClusters.Count > 0)
        {
            sb.AppendLine("| CPU 集群 | 均值 (MHz) | 峰值 (MHz) | 上限 (MHz) |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var c in stats.CpuClusters)
                sb.AppendLine($"| {Cell(c.Label)} | {c.AvgMhz} | {c.PeakMhz} | {c.MaxMhz} |");
            sb.AppendLine();
        }
    }

    /// <summary>表格单元格转义：避免 | 破坏列、换行断表。</summary>
    private static string Cell(string? value)
        => (value ?? string.Empty).Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    /// <summary>行内文本转义：去掉换行、转义反引号，避免注入额外 Markdown 结构。</summary>
    private static string Inline(string? value)
        => (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Replace("`", "'");
}
