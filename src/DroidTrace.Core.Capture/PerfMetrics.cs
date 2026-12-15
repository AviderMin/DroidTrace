using System.Globalization;
using System.Text;

namespace DroidTrace.Core.Capture;

/// <summary>单个 CPU 频率集群（如 C0-3、C4-6、C7）的实时频率读数（单位：MHz）。</summary>
public sealed record CpuClusterFreq(
    string Policy,
    string Cpus,
    int CurrentMhz,
    int MaxMhz,
    IReadOnlyList<int>? AvailableMhz = null)
{
    public string Label => string.IsNullOrWhiteSpace(Cpus)
        ? Policy
        : $"C{Cpus}";
}

/// <summary>单次性能采样快照，涵盖帧率（FPS）与 CPU / GPU / DDR 频率。</summary>
public sealed record PerfSample(
    long Seq,
    DateTimeOffset Timestamp,
    double? Fps,
    string? FpsSource,
    IReadOnlyList<CpuClusterFreq> CpuClusters,
    int? GpuMhz,
    int? GpuMaxMhz,
    int? GpuBusyPercent,
    string? GpuSource,
    double? DdrValue,
    string? DdrUnit,
    double? DdrMaxValue,
    string? DdrSource,
    IReadOnlyList<int>? GpuAvailableMhz = null,
    IReadOnlyList<int>? DdrAvailableMhz = null);

/// <summary>某 CPU 集群在采样窗口内的频率统计。</summary>
public sealed record CpuClusterStats(string Label, int AvgMhz, int PeakMhz, int MaxMhz);

/// <summary>性能采样汇总统计，用于界面 KPI、报告摘要与 AI/CLI 响应。</summary>
public sealed record PerfStats(
    int SampleCount,
    double? AvgFps,
    double? MinFps,
    double? MaxFps,
    int? AvgGpuMhz,
    int? PeakGpuMhz,
    double? AvgDdr,
    double? PeakDdr,
    string? DdrUnit,
    IReadOnlyList<CpuClusterStats> CpuClusters)
{
    public static PerfStats Empty { get; } = new(
        0, null, null, null, null, null, null, null, null, Array.Empty<CpuClusterStats>());
}

/// <summary>
/// 生成跨 SoC 兼容、单连接执行且不含内嵌单引号的 POSIX sh 性能采样命令，
/// 一次输出 FPS 与 CPU / GPU / DDR 全部指标。
/// </summary>
public static class PerfSamplerScript
{
    // 严格禁止出现单引号 '，以便直接包裹在 su -c '...' / sh -c '...' 内通过 exec-out 执行。
    public const string SampleBody =
        "ts=$(date +%s%3N 2>/dev/null); " +
        "case \"$ts\" in \"\"|*[!0-9]*) ts=$(date +%s 2>/dev/null) ;; esac; " +
        "fps=\"\"; fps_src=\"\"; " +
        "for fp in /sys/class/drm/sde-crtc-0/measured_fps /sys/class/drm/card0-DSI-1/measured_fps /sys/class/graphics/fb0/measured_fps /sys/devices/platform/soc/*.qcom,mdss_mdp/drm/card0/sde-crtc-0/measured_fps; do " +
        "if [ -r \"$fp\" ]; then line=$(cat \"$fp\" 2>/dev/null); set -- $line; " +
        "if [ \"$1\" = \"fps:\" ] && [ -n \"$2\" ]; then fps=\"$2\"; fps_src=\"drm_fps\"; break; fi; fi; " +
        "done; " +
        "if [ -z \"$fps\" ] && [ -r /sys/kernel/fpsgo/fstb/fpsgo_status ]; then " +
        "while IFS= read -r fl; do case \"$fl\" in *fps:*|*FPS:*) set -- $fl; prev=\"\"; for tk in $fl; do if [ \"$prev\" = \"fps:\" ] || [ \"$prev\" = \"FPS:\" ]; then fps=\"$tk\"; fps_src=\"mtk_fpsgo\"; break; fi; prev=\"$tk\"; done; [ -n \"$fps\" ] && break ;; esac; done < /sys/kernel/fpsgo/fstb/fpsgo_status; " +
        "fi; " +
        "cpu=\"\"; " +
        "for p in /sys/devices/system/cpu/cpufreq/policy*; do " +
        "[ -d \"$p\" ] || continue; " +
        "cur=$(cat \"$p/scaling_cur_freq\" 2>/dev/null || cat \"$p/cpuinfo_cur_freq\" 2>/dev/null); " +
        "[ -n \"$cur\" ] || continue; " +
        "mx=$(cat \"$p/cpuinfo_max_freq\" 2>/dev/null || cat \"$p/scaling_max_freq\" 2>/dev/null); " +
        "rc=$(cat \"$p/related_cpus\" 2>/dev/null); rc_c=\"\"; " +
        "for c in $rc; do rc_c=\"${rc_c:+$rc_c-}$c\"; done; " +
        "av=$(cat \"$p/scaling_available_frequencies\" 2>/dev/null); av_c=\"\"; " +
        "for f in $av; do av_c=\"${av_c:+$av_c-}$f\"; done; " +
        "pn=\"${p##*/}\"; cpu=\"${cpu:+$cpu,}$pn:$rc_c:$cur:$mx:$av_c\"; " +
        "done; " +
        "if [ -z \"$cpu\" ]; then " +
        "for p in /sys/devices/system/cpu/cpu[0-9]*; do " +
        "[ -d \"$p/cpufreq\" ] || continue; " +
        "cur=$(cat \"$p/cpufreq/scaling_cur_freq\" 2>/dev/null || cat \"$p/cpufreq/cpuinfo_cur_freq\" 2>/dev/null); " +
        "[ -n \"$cur\" ] || continue; " +
        "mx=$(cat \"$p/cpufreq/cpuinfo_max_freq\" 2>/dev/null || cat \"$p/cpufreq/scaling_max_freq\" 2>/dev/null); " +
        "av=$(cat \"$p/cpufreq/scaling_available_frequencies\" 2>/dev/null); av_c=\"\"; " +
        "for f in $av; do av_c=\"${av_c:+$av_c-}$f\"; done; " +
        "pn=\"${p##*/}\"; id=\"${pn#cpu}\"; cpu=\"${cpu:+$cpu,}$pn:$id:$cur:$mx:$av_c\"; " +
        "done; fi; " +
        "gpu=\"\"; gpu_max=\"\"; gpu_busy=\"\"; gpu_src=\"\"; " +
        "if [ -r /sys/class/kgsl/kgsl-3d0/gpuclk ]; then " +
        "gpu=$(cat /sys/class/kgsl/kgsl-3d0/gpuclk 2>/dev/null); " +
        "gpu_max=$(cat /sys/class/kgsl/kgsl-3d0/max_gpuclk 2>/dev/null || cat /sys/class/kgsl/kgsl-3d0/devfreq/max_freq 2>/dev/null); " +
        "gpu_busy=$(cat /sys/class/kgsl/kgsl-3d0/gpu_busy_percentage 2>/dev/null); " +
        "gpu_src=\"kgsl\"; " +
        "elif [ -r /sys/class/kgsl/kgsl-3d0/devfreq/cur_freq ]; then " +
        "gpu=$(cat /sys/class/kgsl/kgsl-3d0/devfreq/cur_freq 2>/dev/null); " +
        "gpu_max=$(cat /sys/class/kgsl/kgsl-3d0/devfreq/max_freq 2>/dev/null); " +
        "gpu_busy=$(cat /sys/class/kgsl/kgsl-3d0/gpu_busy_percentage 2>/dev/null); " +
        "gpu_src=\"kgsl_devfreq\"; " +
        "elif [ -r /sys/class/misc/mali0/device/clock ]; then " +
        "gpu=$(cat /sys/class/misc/mali0/device/clock 2>/dev/null); " +
        "gpu_src=\"mali_clk\"; " +
        "else " +
        "for gd in /sys/class/devfreq/*gpu* /sys/class/devfreq/*mali* /sys/class/devfreq/*kgsl*; do " +
        "if [ -r \"$gd/cur_freq\" ]; then " +
        "gpu=$(cat \"$gd/cur_freq\" 2>/dev/null); " +
        "gpu_max=$(cat \"$gd/max_freq\" 2>/dev/null); " +
        "gpu_src=\"${gd##*/}\"; break; fi; " +
        "done; fi; " +
        "gpu_av=$(cat /sys/class/kgsl/kgsl-3d0/gpu_available_frequencies 2>/dev/null); " +
        "if [ -z \"$gpu_av\" ]; then for gf in /sys/class/devfreq/*gpu*/available_frequencies /sys/class/devfreq/*mali*/available_frequencies /sys/class/devfreq/*kgsl*/available_frequencies; do if [ -r \"$gf\" ]; then gpu_av=$(cat \"$gf\" 2>/dev/null); break; fi; done; fi; " +
        "ga=\"\"; for f in $gpu_av; do ga=\"${ga:+$ga-}$f\"; done; " +
        "ddr=\"\"; ddr_max=\"\"; ddr_unit=\"\"; ddr_src=\"\"; ddir=\"\"; " +
        "if [ -r /sys/devices/system/cpu/bus_dcvs/DDR/cur_freq ]; then " +
        "ddr=$(cat /sys/devices/system/cpu/bus_dcvs/DDR/cur_freq 2>/dev/null); " +
        "ddr_max=$(cat /sys/devices/system/cpu/bus_dcvs/DDR/max_freq 2>/dev/null); " +
        "ddr_unit=\"MHz\"; ddr_src=\"bus_dcvs_ddr\"; " +
        "elif [ -r /sys/kernel/debug/clk/measure_only_mccc_clk/clk_rate ]; then " +
        "ddr=$(cat /sys/kernel/debug/clk/measure_only_mccc_clk/clk_rate 2>/dev/null); " +
        "ddr_unit=\"MHz\"; ddr_src=\"clk_mccc\"; " +
        "else " +
        "for dd in /sys/devices/system/cpu/bus_dcvs/DDR/*/cur_freq /sys/class/devfreq/*ddrfreq*/cur_freq /sys/class/devfreq/*mif*/cur_freq /sys/class/devfreq/*dram*/cur_freq /sys/class/devfreq/*dvfsrc*/cur_freq; do " +
        "if [ -r \"$dd\" ]; then " +
        "v=$(cat \"$dd\" 2>/dev/null); " +
        "case \"$v\" in \"\"|*[!0-9]*) continue ;; esac; " +
        "if [ \"$v\" -gt 0 ]; then " +
        "ddr=\"$v\"; ddir=\"${dd%/cur_freq}\"; " +
        "ddr_max=$(cat \"$ddir/max_freq\" 2>/dev/null); " +
        "ddr_unit=\"MHz\"; ddr_src=\"${ddir##*/}\"; break; fi; fi; " +
        "done; fi; " +
        "if [ -z \"$ddr\" ]; then " +
        "best=0; best_max=0; " +
        "for dd in /sys/class/devfreq/*llcc-ddr-bw* /sys/class/devfreq/*llcc-ddr-lat* /sys/class/devfreq/*ddr-bw*; do " +
        "if [ -r \"$dd/cur_freq\" ]; then " +
        "v=$(cat \"$dd/cur_freq\" 2>/dev/null); case \"$v\" in \"\"|*[!0-9]*) v=0 ;; esac; " +
        "if [ \"$v\" -gt \"$best\" ]; then best=\"$v\"; fi; " +
        "m=$(cat \"$dd/max_freq\" 2>/dev/null); case \"$m\" in \"\"|*[!0-9]*) m=0 ;; esac; " +
        "if [ \"$m\" -gt \"$best_max\" ]; then best_max=\"$m\"; fi; " +
        "fi; done; " +
        "if [ \"$best\" -gt 0 ]; then " +
        "ddr=\"$best\"; if [ \"$best_max\" -gt 0 ]; then ddr_max=\"$best_max\"; fi; " +
        "ddr_unit=\"MB/s\"; ddr_src=\"qcom_ddr_bw\"; fi; " +
        "fi; " +
        "ddr_av=$(cat /sys/devices/system/cpu/bus_dcvs/DDR/available_frequencies 2>/dev/null); " +
        "if [ -z \"$ddr_av\" ] && [ -n \"$ddir\" ] && [ -r \"$ddir/available_frequencies\" ]; then ddr_av=$(cat \"$ddir/available_frequencies\" 2>/dev/null); fi; " +
        "da=\"\"; for f in $ddr_av; do da=\"${da:+$da-}$f\"; done; " +
        "printf \"PERF|ts=%s|fps=%s|fps_src=%s|cpu=%s|gpu=%s|gpu_max=%s|gpu_busy=%s|gpu_src=%s|gpu_avail=%s|ddr=%s|ddr_max=%s|ddr_unit=%s|ddr_src=%s|ddr_avail=%s\\n\" " +
        "\"$ts\" \"$fps\" \"$fps_src\" \"$cpu\" \"$gpu\" \"$gpu_max\" \"$gpu_busy\" \"$gpu_src\" \"$ga\" \"$ddr\" \"$ddr_max\" \"$ddr_unit\" \"$ddr_src\" \"$da\"";

    public static string BuildSingleShotCommand(bool useRoot)
    {
        var runner = useRoot ? "su" : "sh";
        return $"{runner} -c '{SampleBody}'";
    }

    public static string BuildStreamCommand(bool useRoot, double intervalSeconds = 1)
    {
        // 支持小数秒（如 0.2 = 200ms）；toybox/busybox 的 sleep 均接受小数秒。
        var sec = Math.Clamp(intervalSeconds, 0.1, 60);
        var secText = sec.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var runner = useRoot ? "su" : "sh";
        return $"{runner} -c 'while true; do {SampleBody}; sleep {secText}; done'";
    }
}

/// <summary>解析 <see cref="PerfSamplerScript"/> 输出的 <c>PERF|...</c> 采样行并统一频率单位。</summary>
public static class PerfMetricsParser
{
    public static PerfSample? ParseLine(string line, long seq = 0)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;

        var trimmed = line.Trim();
        if (!trimmed.StartsWith("PERF|", StringComparison.Ordinal))
            return null;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in trimmed.AsSpan(5).ToString().Split('|'))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            var key = part[..eq].Trim();
            var val = part[(eq + 1)..].Trim();
            fields[key] = val;
        }

        var timestamp = ParseTimestamp(fields.GetValueOrDefault("ts"));
        var fps = TryParseDouble(fields.GetValueOrDefault("fps"));
        var fpsSource = NullIfEmpty(fields.GetValueOrDefault("fps_src"));

        var clusters = ParseCpuClusters(fields.GetValueOrDefault("cpu"));

        var rawGpu = TryParseDouble(fields.GetValueOrDefault("gpu"));
        int? gpuMhz = rawGpu is >= 0 ? NormalizeToMhz(rawGpu.Value) : null;
        var rawGpuMax = TryParseDouble(fields.GetValueOrDefault("gpu_max"));
        int? gpuMaxMhz = rawGpuMax is >= 0 ? NormalizeToMhz(rawGpuMax.Value) : null;
        var gpuBusy = ParseBusyPercent(fields.GetValueOrDefault("gpu_busy"));
        var gpuSource = NullIfEmpty(fields.GetValueOrDefault("gpu_src"));

        var ddrUnit = NullIfEmpty(fields.GetValueOrDefault("ddr_unit"));
        var rawDdr = TryParseDouble(fields.GetValueOrDefault("ddr"));
        var rawDdrMax = TryParseDouble(fields.GetValueOrDefault("ddr_max"));
        double? ddrValue = rawDdr is >= 0
            ? (string.Equals(ddrUnit, "MHz", StringComparison.OrdinalIgnoreCase) ? NormalizeToMhz(rawDdr.Value) : rawDdr.Value)
            : null;
        double? ddrMax = rawDdrMax is >= 0
            ? (string.Equals(ddrUnit, "MHz", StringComparison.OrdinalIgnoreCase) ? NormalizeToMhz(rawDdrMax.Value) : rawDdrMax.Value)
            : null;
        var ddrSource = NullIfEmpty(fields.GetValueOrDefault("ddr_src"));
        var gpuAvail = ParseFreqList(fields.GetValueOrDefault("gpu_avail"), toMhz: true);
        var ddrAvail = ParseFreqList(
            fields.GetValueOrDefault("ddr_avail"),
            toMhz: string.Equals(ddrUnit, "MHz", StringComparison.OrdinalIgnoreCase));

        return new PerfSample(
            seq,
            timestamp,
            fps,
            fpsSource,
            clusters,
            gpuMhz,
            gpuMaxMhz,
            gpuBusy,
            gpuSource,
            ddrValue,
            ddrUnit,
            ddrMax,
            ddrSource,
            gpuAvail,
            ddrAvail);
    }

    public static int NormalizeToMhz(double raw)
    {
        if (raw >= 10_000_000d)
            return (int)Math.Round(raw / 1_000_000d);
        if (raw >= 10_000d)
            return (int)Math.Round(raw / 1_000d);
        return (int)Math.Round(raw);
    }

    public static string CompressCpuRange(string? rawCpus)
    {
        if (string.IsNullOrWhiteSpace(rawCpus))
            return string.Empty;

        // 先按空格/逗号分词；每个 token 可能是单值 "3"、区间 "0-3"，
        // 也可能是 shell related_cpus 拼出的多段 "-" 列表（如 "0-1-2-3"）。
        var set = new SortedSet<int>();
        foreach (var token in rawCpus.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Split('-', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var lo)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hi)
                && hi >= lo)
            {
                // a-b 区间展开
                for (var n = lo; n <= hi && n - lo < 1024; n++)
                    set.Add(n);
            }
            else
            {
                foreach (var p in parts)
                    if (int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                        set.Add(n);
            }
        }

        if (set.Count == 0)
            return rawCpus.Trim();

        var nums = set.ToArray();
        var ranges = new List<string>();
        var start = nums[0];
        var prev = nums[0];
        for (var i = 1; i < nums.Length; i++)
        {
            if (nums[i] == prev + 1)
            {
                prev = nums[i];
                continue;
            }
            ranges.Add(start == prev ? start.ToString(CultureInfo.InvariantCulture) : $"{start}-{prev}");
            start = nums[i];
            prev = nums[i];
        }
        ranges.Add(start == prev ? start.ToString(CultureInfo.InvariantCulture) : $"{start}-{prev}");
        return string.Join(',', ranges);
    }

    private static IReadOnlyList<CpuClusterFreq> ParseCpuClusters(string? rawCpu)
    {
        if (string.IsNullOrWhiteSpace(rawCpu))
            return Array.Empty<CpuClusterFreq>();

        var list = new List<CpuClusterFreq>();
        foreach (var entry in rawCpu.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var segs = entry.Split(':');
            if (segs.Length < 3)
                continue;

            var policy = segs[0].Trim();
            var cpus = CompressCpuRange(segs[1]);
            var curRaw = TryParseDouble(segs[2]);
            if (curRaw is null or <= 0)
                continue;

            var maxRaw = segs.Length >= 4 ? TryParseDouble(segs[3]) : null;
            var curMhz = NormalizeToMhz(curRaw.Value);
            var maxMhz = maxRaw is > 0 ? NormalizeToMhz(maxRaw.Value) : curMhz;

            IReadOnlyList<int>? avail = null;
            if (segs.Length >= 5 && !string.IsNullOrWhiteSpace(segs[4]))
            {
                var freqs = ParseFreqList(segs[4], toMhz: true);
                if (freqs is { Count: > 0 })
                    avail = freqs;
            }

            list.Add(new CpuClusterFreq(policy, string.IsNullOrEmpty(cpus) ? policy : cpus, curMhz, maxMhz, avail));
        }

        return list;
    }

    private static DateTimeOffset ParseTimestamp(string? rawTs)
    {
        if (long.TryParse(rawTs, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val) && val > 0)
        {
            return val >= 100_000_000_000L
                ? DateTimeOffset.FromUnixTimeMilliseconds(val).ToLocalTime()
                : DateTimeOffset.FromUnixTimeSeconds(val).ToLocalTime();
        }
        return DateTimeOffset.Now;
    }

    private static double? TryParseDouble(string? s)
    {
        if (!double.TryParse(s?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            return null;
        // 过滤 NaN / Infinity，避免污染后续统计
        return double.IsFinite(v) ? v : null;
    }

    /// <summary>解析以 '-' 分隔的频率列表（如 300000-1000000-1800000），按需归一化为 MHz。</summary>
    private static IReadOnlyList<int>? ParseFreqList(string? raw, bool toMhz)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var values = raw
            .Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                ? (toMhz ? NormalizeToMhz(d) : (int)Math.Round(d))
                : (int?)null)
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .Distinct()
            .OrderBy(x => x)
            .ToArray();
        return values.Length == 0 ? null : values;
    }

    private static int? ParseBusyPercent(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var clean = raw.Replace("%", string.Empty, StringComparison.Ordinal).Trim();
        return int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static string? NullIfEmpty(string? s)
        => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>性能指标 CSV 读写与统计学汇总。</summary>
public static class PerfMetricsCsv
{
    public const string Header =
        "timestamp,elapsed_ms,fps,fps_source,cpu_mhz,gpu_mhz,gpu_max_mhz,gpu_busy_pct,gpu_source,ddr_value,ddr_unit,ddr_max,ddr_source";

    public static string FormatRow(PerfSample sample, DateTimeOffset origin)
    {
        ArgumentNullException.ThrowIfNull(sample);
        var elapsedMs = Math.Max(0L, (long)(sample.Timestamp - origin).TotalMilliseconds);
        var fps = sample.Fps?.ToString("F1", CultureInfo.InvariantCulture) ?? string.Empty;
        var cpu = string.Join(';', sample.CpuClusters.Select(c => $"{c.Label}:{c.CurrentMhz}/{c.MaxMhz}"));
        var gpu = sample.GpuMhz?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        var gpuMax = sample.GpuMaxMhz?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        var gpuBusy = sample.GpuBusyPercent?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        var ddr = sample.DdrValue?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        var ddrMax = sample.DdrMaxValue?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

        return string.Join(',',
            sample.Timestamp.ToString("O", CultureInfo.InvariantCulture),
            elapsedMs.ToString(CultureInfo.InvariantCulture),
            fps,
            SanitizeField(sample.FpsSource),
            SanitizeField(cpu),
            gpu,
            gpuMax,
            gpuBusy,
            SanitizeField(sample.GpuSource),
            ddr,
            SanitizeField(sample.DdrUnit),
            ddrMax,
            SanitizeField(sample.DdrSource));
    }

    public static PerfStats Summarize(IReadOnlyList<PerfSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0)
            return PerfStats.Empty;

        var fpsValues = samples.Where(s => s.Fps.HasValue).Select(s => s.Fps!.Value).ToArray();
        var gpuValues = samples.Where(s => s.GpuMhz.HasValue).Select(s => s.GpuMhz!.Value).ToArray();
        var ddrValues = samples.Where(s => s.DdrValue.HasValue).Select(s => s.DdrValue!.Value).ToArray();
        var ddrUnit = samples.Select(s => s.DdrUnit).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));

        var clusterAcc = new List<(string Label, List<int> Curs, int MaxMhz)>();
        var clusterIdx = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sample in samples)
        {
            foreach (var c in sample.CpuClusters)
            {
                var label = c.Label;
                if (!clusterIdx.TryGetValue(label, out var idx))
                {
                    idx = clusterAcc.Count;
                    clusterIdx[label] = idx;
                    clusterAcc.Add((label, new List<int>(), c.MaxMhz));
                }
                var item = clusterAcc[idx];
                item.Curs.Add(c.CurrentMhz);
                if (c.MaxMhz > item.MaxMhz)
                    clusterAcc[idx] = (item.Label, item.Curs, c.MaxMhz);
            }
        }

        var cpuStats = clusterAcc
            .Select(c => new CpuClusterStats(
                c.Label,
                (int)Math.Round(c.Curs.Average()),
                c.Curs.Max(),
                c.MaxMhz))
            .ToArray();

        return new PerfStats(
            samples.Count,
            fpsValues.Length > 0 ? Math.Round(fpsValues.Average(), 1) : null,
            fpsValues.Length > 0 ? Math.Round(fpsValues.Min(), 1) : null,
            fpsValues.Length > 0 ? Math.Round(fpsValues.Max(), 1) : null,
            gpuValues.Length > 0 ? (int)Math.Round(gpuValues.Average()) : null,
            gpuValues.Length > 0 ? gpuValues.Max() : null,
            ddrValues.Length > 0 ? Math.Round(ddrValues.Average(), 1) : null,
            ddrValues.Length > 0 ? Math.Round(ddrValues.Max(), 1) : null,
            ddrUnit,
            cpuStats);
    }

    public static IReadOnlyList<PerfSample> ReadSamples(string csvPath)
    {
        if (string.IsNullOrWhiteSpace(csvPath) || !File.Exists(csvPath))
            return Array.Empty<PerfSample>();

        var result = new List<PerfSample>();
        long seq = 0;
        foreach (var raw in File.ReadLines(csvPath, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("timestamp,", StringComparison.OrdinalIgnoreCase))
                continue;

            var cols = line.Split(',');
            if (cols.Length < 13)
                continue;

            var ts = DateTimeOffset.TryParse(cols[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedTs)
                ? parsedTs
                : DateTimeOffset.Now;

            double? fps = double.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : null;
            var fpsSrc = NullIfEmpty(cols[3]);
            var clusters = ParseCsvCpuClusters(cols[4]);
            int? gpu = int.TryParse(cols[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var g) ? g : null;
            int? gpuMax = int.TryParse(cols[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var gm) ? gm : null;
            int? gpuBusy = int.TryParse(cols[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out var gb) ? gb : null;
            var gpuSrc = NullIfEmpty(cols[8]);
            double? ddr = double.TryParse(cols[9], NumberStyles.Float, CultureInfo.InvariantCulture, out var dv) ? dv : null;
            var ddrUnit = NullIfEmpty(cols[10]);
            double? ddrMax = double.TryParse(cols[11], NumberStyles.Float, CultureInfo.InvariantCulture, out var dm) ? dm : null;
            var ddrSrc = NullIfEmpty(cols[12]);

            result.Add(new PerfSample(++seq, ts, fps, fpsSrc, clusters, gpu, gpuMax, gpuBusy, gpuSrc, ddr, ddrUnit, ddrMax, ddrSrc));
        }

        return result;
    }

    public static PerfStats ReadStats(string csvPath) => Summarize(ReadSamples(csvPath));

    private static IReadOnlyList<CpuClusterFreq> ParseCsvCpuClusters(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<CpuClusterFreq>();

        var list = new List<CpuClusterFreq>();
        var idx = 0;
        foreach (var item in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = item.IndexOf(':');
            if (colon <= 0)
                continue;
            var label = item[..colon].Trim();
            var cpus = label.StartsWith('C') ? label[1..] : label;
            var freqPart = item[(colon + 1)..];
            var slash = freqPart.IndexOf('/');
            if (slash <= 0)
                continue;

            if (int.TryParse(freqPart[..slash], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cur)
                && int.TryParse(freqPart[(slash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var max))
            {
                list.Add(new CpuClusterFreq($"policy{idx++}", cpus, cur, max));
            }
        }
        return list;
    }

    private static string SanitizeField(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Trim().Replace(',', ';').Replace('\r', ' ').Replace('\n', ' ');

    private static string? NullIfEmpty(string s)
        => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
