using System.Collections.Concurrent;
using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Packager;
using DroidTrace.Core.Privilege;

namespace DroidTrace.App.WinUI.Services;

/// <summary>单个设备的活跃采集上下文。</summary>
public sealed class ActiveCapture
{
    private int _anomalyCount;

    public required int TransportId { get; init; }
    public required DeviceSessionContext Session { get; init; }
    public required CaptureCapabilities Caps { get; init; }
    public required CaptureRunner Runner { get; init; }
    public required CancellationTokenSource Cts { get; init; }
    public required Task RunTask { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required string WorkDir { get; init; }
    public required TimelineMarkerManager Markers { get; init; }
    public AnomalyWatcher Anomaly { get; } = new();
    public ConcurrentDictionary<string, long> JobBytes { get; init; } = new();

    public long TotalBytes => JobBytes.Values.Sum();
    public int AnomalyCount => Volatile.Read(ref _anomalyCount);
    public void AddAnomalies(int delta) => Interlocked.Add(ref _anomalyCount, delta);
}

/// <summary>
/// 采集协调器：负责启动 <see cref="CaptureRunner"/>、实时统计各任务字节数、停止后构建 summary/manifest 并调用
/// <see cref="ZipPackager"/> 产出 ZIP。
/// </summary>
public sealed class CaptureCoordinator
{
    private sealed class ProgressAdapter(Action<CaptureProgress> onReport) : IProgress<CaptureProgress>
    {
        public void Report(CaptureProgress value) => onReport(value);
    }

    private readonly AdbClient _adb;

    public CaptureCoordinator(AdbClient adb) => _adb = adb;

    public async Task<ActiveCapture> StartAsync(
        DeviceSessionContext session,
        CapturePreset preset,
        string workDir,
        CancellationToken outer,
        CancellationToken ct = default)
    {
        var facts = await CapabilityProbe.DetectAsync(_adb, session.TransportId, null, ct).ConfigureAwait(false);
        ICaptureProvider provider = facts.HasRoot
            ? new AdbSuProvider(_adb, session.TransportId)
            : new AdbProvider(_adb, session.TransportId);

        var caps = await provider.ProbeAsync(ct).ConfigureAwait(false);
        var plan = CapturePresetFilter.Apply(provider.BuildPlan(caps), preset);

        Directory.CreateDirectory(workDir);
        var runner = new CaptureRunner(_adb, session.TransportId, workDir);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        var jobBytes = new ConcurrentDictionary<string, long>();
        var progress = new ProgressAdapter(p => jobBytes[p.JobId] = p.BytesWritten);
        var runTask = runner.RunAsync(plan, progress, cts.Token);

        return new ActiveCapture
        {
            TransportId = session.TransportId,
            Session = session,
            Caps = caps,
            Runner = runner,
            Cts = cts,
            RunTask = runTask,
            StartedAt = DateTimeOffset.Now,
            WorkDir = workDir,
            Markers = new TimelineMarkerManager(DateTimeOffset.Now, 0),
            JobBytes = jobBytes,
        };
    }

    public async Task<ExportVm> StopAsync(
        ActiveCapture cap,
        bool redact,
        string? exportDir = null,
        IReadOnlyList<PerfSample>? livePerf = null,
        CancellationToken ct = default)
    {
        try { cap.Cts.Cancel(); } catch { }
        try { await cap.RunTask.ConfigureAwait(false); } catch (OperationCanceledException) { } catch { }
        try { cap.Cts.Dispose(); } catch { }

        await EnsureExportArtifactsAsync(cap, livePerf, ct).ConfigureAwait(false);

        var props = ReadProps(Path.Combine(cap.WorkDir, "dumps", "props.txt"));
        string G(string k, string fallback = "—") => props.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
        var serialNo = G("ro.serialno", cap.Session.Info.SerialNo);

        var device = new DeviceSummary(
            G("ro.product.model", cap.Session.Info.Model ?? "—"),
            G("ro.product.manufacturer", "—"),
            G("ro.build.version.release", cap.Session.Info.AndroidVersion ?? "—"),
            int.TryParse(G("ro.build.version.sdk", "0"), out var sdk) ? sdk : 0,
            G("ro.build.display.id", "—"),
            G("ro.kernel.version", "—"),
            serialNo,
            cap.Session.TransportType.ToString(),
            $"{cap.Session.Serial} / tid={cap.Session.TransportId}");

        var files = Directory.Exists(cap.WorkDir)
            ? Directory.GetFiles(cap.WorkDir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(cap.WorkDir, f)).ToArray()
            : Array.Empty<string>();

        var stoppedAt = DateTimeOffset.Now;
        var markers = cap.Markers.Snapshot();
        var perfStats = PerfMetricsCsv.ReadStats(Path.Combine(cap.WorkDir, "perf", "perf_metrics.csv"));
        var summary = new CaptureSummary
        {
            Title = "DroidTrace 诊断报告",
            Mode = cap.Caps.Mode,
            Device = device,
            StartedAt = cap.StartedAt,
            StoppedAt = stoppedAt,
            Files = files,
            JobResults = cap.Runner.Results,
            Markers = markers,
            PerfStats = perfStats.SampleCount > 0 ? perfStats : null,
        };

        // 提前构建脱敏选项，供 manifest 哈希与摘要/打包复用，保证内容一致
        var options = redact
            ? new RedactionOptions(Literals: new[] { serialNo, cap.Session.Serial }
                .Where(x => !string.IsNullOrWhiteSpace(x) && x.Length >= 4)
                .Distinct()
                .ToArray())
            : RedactionOptions.None;

        var manifestFiles = new List<ManifestFile>();
        foreach (var f in files)
        {
            var full = Path.Combine(cap.WorkDir, f);
            if (File.Exists(full))
                manifestFiles.Add(await ManifestBuilder.DescribeFileAsync(f, full, options, ct).ConfigureAwait(false));
        }
        var manifest = ManifestBuilder.Build(device, cap.Caps.Mode, cap.StartedAt, stoppedAt,
            cap.Caps.Enabled, manifestFiles, cap.Runner.Results);

        var summaryMd = SummaryBuilder.Build(summary);
        var summaryForVm = Redactor.Redact(summaryMd, options);
        var outDir = string.IsNullOrWhiteSpace(exportDir) ? Path.GetTempPath() : exportDir;
        Directory.CreateDirectory(outDir);
        var zipPath = Path.Combine(outDir, $"DroidTrace_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
        var zip = await new ZipPackager(options).PackageAsync(cap.WorkDir, zipPath, new Dictionary<string, string>
        {
            ["summary.md"] = summaryMd,
            ["manifest.json"] = ManifestBuilder.Serialize(manifest),
        }, ct).ConfigureAwait(false);

        var zipSize = File.Exists(zip) ? new FileInfo(zip).Length : 0;
        var elapsedSec = (int)Math.Max(0, (stoppedAt - cap.StartedAt).TotalSeconds);

        var jobs = cap.Runner.Results
            .OrderBy(r => r.JobId)
            .Select(r => new JobVm(r.JobId, r.Status.ToString(), r.BytesWritten, r.DurationMs, r.ErrorMessage))
            .ToArray();

        return new ExportVm(
            zip,
            zipSize,
            device.Model,
            elapsedSec,
            markers.Count,
            cap.AnomalyCount,
            summaryForVm,
            jobs);
    }

    /// <summary>
    /// 确保导出包内含「完整设备 prop」与「性能记录 CSV」：
    /// 重新抓取一份完整 getprop 写入 dumps/props.txt；若有实时监控缓冲则写入 perf/perf_metrics.csv。
    /// 二者都在打包前落盘，因此会进入 ZIP 与 manifest。
    /// </summary>
    private async Task EnsureExportArtifactsAsync(ActiveCapture cap, IReadOnlyList<PerfSample>? livePerf, CancellationToken ct)
    {
        // 完整设备属性（覆盖/补齐）
        try
        {
            var propsText = await _adb.ShellAsync(cap.TransportId, "getprop", ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(propsText))
            {
                var dir = Path.Combine(cap.WorkDir, "dumps");
                Directory.CreateDirectory(dir);
                await File.WriteAllTextAsync(Path.Combine(dir, "props.txt"), propsText, ct).ConfigureAwait(false);
            }
        }
        catch { /* 设备可能已离线，保留采集阶段已写入的 props */ }

        // 性能记录 CSV（优先使用实时监控缓冲，200ms 采样）
        if (livePerf is { Count: > 0 })
        {
            try
            {
                var dir = Path.Combine(cap.WorkDir, "perf");
                Directory.CreateDirectory(dir);
                var origin = livePerf[0].Timestamp;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine(PerfMetricsCsv.Header);
                foreach (var s in livePerf)
                    sb.AppendLine(PerfMetricsCsv.FormatRow(s, origin));
                await File.WriteAllTextAsync(Path.Combine(dir, "perf_metrics.csv"), sb.ToString(), ct).ConfigureAwait(false);
            }
            catch { /* 保留采集阶段已写入的 CSV */ }
        }
    }

    private static Dictionary<string, string> ReadProps(string path)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path))
            return dict;
        foreach (var line in File.ReadLines(path))
        {
            var l = line.Trim();
            if (!l.StartsWith('['))
                continue;
            var close = l.IndexOf(']');
            if (close <= 1)
                continue;
            var key = l[1..close];
            var rest = l[(close + 1)..].Trim();
            if (rest.StartsWith('[') && rest.EndsWith(']'))
                dict[key] = rest[1..^1];
        }
        return dict;
    }
}
