using DroidTrace.Core.Privilege;

namespace DroidTrace.Core.Capture;

/// <summary>采集场景预设。</summary>
public enum CapturePreset
{
    /// <summary>最大化采集当前权限下所有可用诊断项。</summary>
    MaxCapability,

    /// <summary>聚焦应用闪退与 ANR 现场（精简底层内核快照）。</summary>
    AppCrash,

    /// <summary>聚焦内核、SELinux 与系统服务底层诊断。</summary>
    SystemDiagnosis,
}

/// <summary>按采集场景预设裁剪 <see cref="CapturePlan"/> 中的任务集合。</summary>
public static class CapturePresetFilter
{
    private static readonly HashSet<CaptureKind> AppCrashKinds =
    [
        CaptureKind.LogcatAll,
        CaptureKind.LogcatCrash,
        CaptureKind.Props,
        CaptureKind.Anr,
        CaptureKind.Tombstones,
        CaptureKind.Dropbox,
        CaptureKind.PerfMetrics,
    ];

    private static readonly HashSet<CaptureKind> SystemDiagnosisKinds =
    [
        CaptureKind.LogcatAll,
        CaptureKind.KernelLog,
        CaptureKind.SelinuxAvc,
        CaptureKind.Props,
        CaptureKind.DumpsysSummary,
        CaptureKind.PerfMetrics,
    ];

    public static CapturePlan Apply(CapturePlan plan, CapturePreset preset)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (preset == CapturePreset.MaxCapability || plan.Jobs.Count == 0)
            return plan;

        var allowed = preset switch
        {
            CapturePreset.AppCrash => AppCrashKinds,
            CapturePreset.SystemDiagnosis => SystemDiagnosisKinds,
            _ => null,
        };

        if (allowed is null)
            return plan;

        var filtered = plan.Jobs.Where(j => allowed.Contains(j.Kind)).ToArray();
        return filtered.Length == 0 ? plan : new CapturePlan(filtered);
    }
}
