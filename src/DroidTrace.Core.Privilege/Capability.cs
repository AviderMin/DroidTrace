namespace DroidTrace.Core.Privilege;

/// <summary>采集能力项，用于能力探测后自动勾选最大能力集。</summary>
public enum Capability
{
    LogcatAllBuffers,
    LogcatCrash,
    LogcatRadio,
    KernelLog,
    RestartLog,
    Dropbox,
    DropboxStructured,
    Bugreport,
    Tombstones,
    AnrTraces,
    SelinuxAvc,
    SystemSnapshot,
    PackageSignatures,
    UsageStats,
    ScreenRecord,
    MediaProjection,
    SurfaceFlingerTiming,
    TouchOverlay,
    PerfTelemetry,
}
