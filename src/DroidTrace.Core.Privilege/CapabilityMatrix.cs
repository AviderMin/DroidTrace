namespace DroidTrace.Core.Privilege;

/// <summary>
/// 两模式能力矩阵：ADB（uid=2000）与 Root（ADB + su，uid=0）。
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
        Capability.PerfTelemetry,
    };

    private static readonly IReadOnlySet<Capability> RootSet = new HashSet<Capability>
    {
        Capability.LogcatAllBuffers,
        Capability.LogcatCrash,
        Capability.LogcatRadio,
        Capability.KernelLog,
        Capability.RestartLog,
        Capability.Dropbox,
        Capability.Bugreport,
        Capability.Tombstones,
        Capability.AnrTraces,
        Capability.SelinuxAvc,
        Capability.SystemSnapshot,
        Capability.PerfTelemetry,
    };

    public static CaptureCapabilities Build(CaptureMode mode, DevicePrivilegeFacts facts)
    {
        IReadOnlySet<Capability> set = mode switch
        {
            CaptureMode.Adb => AdbSet,
            CaptureMode.Root => RootSet,
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        return new CaptureCapabilities(mode, set);
    }
}
