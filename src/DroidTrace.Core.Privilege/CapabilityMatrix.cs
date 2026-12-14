namespace DroidTrace.Core.Privilege;

/// <summary>
/// 三模式能力矩阵，严格对应设计蓝图的"最大化抓取矩阵"。
/// </summary>
public static class CapabilityMatrix
{
    private static readonly IReadOnlySet<Capability> AdbSet = new HashSet<Capability>
    {
        Capability.LogcatAllBuffers,
        Capability.LogcatCrash,
        Capability.LogcatRadio,
        Capability.SelinuxAvc,
        Capability.SystemSnapshot,
        Capability.Dropbox,      // 经 dumpsys dropbox / bugreport 间接提取
        Capability.Bugreport,
        Capability.ScreenRecord, // 降级为分段 screenrecord
        Capability.PerfTelemetry,
    };

    private static readonly IReadOnlySet<Capability> ShizukuBaseSet = new HashSet<Capability>
    {
        Capability.LogcatAllBuffers,
        Capability.LogcatCrash,
        Capability.LogcatRadio,
        Capability.DropboxStructured, // 直接调用 DropBoxManager 结构化导出
        Capability.Bugreport,
        Capability.UsageStats,
        Capability.SystemSnapshot,
        Capability.PackageSignatures,
        Capability.SelinuxAvc,
        Capability.MediaProjection,
        Capability.ScreenRecord,
        Capability.PerfTelemetry,
    };

    private static readonly IReadOnlySet<Capability> ShizukuRootExtra = new HashSet<Capability>
    {
        Capability.KernelLog,
        Capability.RestartLog,
        Capability.Tombstones,
        Capability.AnrTraces,
    };

    private static readonly IReadOnlySet<Capability> RootSet = new HashSet<Capability>
    {
        Capability.LogcatAllBuffers,
        Capability.LogcatCrash,
        Capability.LogcatRadio,
        Capability.KernelLog,
        Capability.RestartLog,
        Capability.Dropbox,
        Capability.DropboxStructured,
        Capability.Bugreport,
        Capability.Tombstones,
        Capability.AnrTraces,
        Capability.SelinuxAvc,
        Capability.SystemSnapshot,
        Capability.PackageSignatures,
        Capability.UsageStats,
        Capability.ScreenRecord,
        Capability.MediaProjection,
        Capability.SurfaceFlingerTiming,
        Capability.TouchOverlay,
        Capability.PerfTelemetry,
    };

    public static CaptureCapabilities Build(CaptureMode mode, DevicePrivilegeFacts facts)
    {
        IReadOnlySet<Capability> set = mode switch
        {
            CaptureMode.Adb => AdbSet,
            CaptureMode.Root => RootSet,
            CaptureMode.Shizuku => BuildShizuku(facts),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        return new CaptureCapabilities(mode, set);
    }

    private static IReadOnlySet<Capability> BuildShizuku(DevicePrivilegeFacts facts)
    {
        if (!facts.ShizukuRunsAsRoot)
            return ShizukuBaseSet;
        var union = new HashSet<Capability>(ShizukuBaseSet);
        union.UnionWith(ShizukuRootExtra);
        return union;
    }
}
