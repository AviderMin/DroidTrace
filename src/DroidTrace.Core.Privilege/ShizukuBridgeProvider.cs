namespace DroidTrace.Core.Privilege;

/// <summary>
/// Shizuku API 模式采集提供者：经手机端 Companion 桥接调用 Android Framework API，
/// 拿到纯 shell 难以结构化解析的数据（DropBoxManager / UsageStats / 安装包签名等）。
/// </summary>
public sealed class ShizukuBridgeProvider : ICaptureProvider
{
    private readonly IShizukuBridge _bridge;
    private readonly bool _runsAsRoot;

    public ShizukuBridgeProvider(IShizukuBridge bridge, bool runsAsRoot)
    {
        _bridge = bridge;
        _runsAsRoot = runsAsRoot;
    }

    public CaptureMode Mode => CaptureMode.Shizuku;

    public async Task<CaptureCapabilities> ProbeAsync(CancellationToken ct = default)
    {
        bool available;
        try
        {
            available = await _bridge.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // 连接失败按“不可用”降级处理，与 CapabilityProbe.SafeConnectAsync 语义一致，不向上抛。
            available = false;
        }
        var facts = new DevicePrivilegeFacts(_runsAsRoot, available, available && _runsAsRoot);
        return CapabilityMatrix.Build(CaptureMode.Shizuku, facts);
    }

    public CapturePlan BuildPlan(CaptureCapabilities capabilities)
    {
        var jobs = new List<CaptureJob>();

        if (capabilities.Has(Capability.LogcatAllBuffers))
            jobs.Add(new CaptureJob("logcat_all", CaptureKind.LogcatAll, "logs/logcat_all.txt",
                new ShizukuCall("capture.logcat", new Dictionary<string, string> { ["buffers"] = "all" })));

        if (capabilities.Has(Capability.LogcatCrash))
            jobs.Add(new CaptureJob("logcat_crash", CaptureKind.LogcatCrash, "logs/logcat_crash.txt",
                new ShizukuCall("capture.logcat", new Dictionary<string, string> { ["buffers"] = "crash" })));

        if (capabilities.Has(Capability.DropboxStructured))
            jobs.Add(new CaptureJob("dropbox", CaptureKind.Dropbox, "dumps/dropbox.json",
                new ShizukuCall("dropbox.export")));

        if (capabilities.Has(Capability.UsageStats))
            jobs.Add(new CaptureJob("usagestats", CaptureKind.Other, "dumps/usagestats.json",
                new ShizukuCall("usagestats.export")));

        if (capabilities.Has(Capability.PackageSignatures))
            jobs.Add(new CaptureJob("packages", CaptureKind.Other, "dumps/packages_signatures.json",
                new ShizukuCall("packages.signatures")));

        if (capabilities.Has(Capability.SystemSnapshot))
            jobs.Add(new CaptureJob("props", CaptureKind.Props, "dumps/props.txt",
                new ShizukuCall("system.props")));

        if (capabilities.Has(Capability.KernelLog))
            jobs.Add(new CaptureJob("kernel_dmesg", CaptureKind.KernelLog, "logs/kernel_dmesg.txt",
                new ShizukuCall("dmesg")));

        if (capabilities.Has(Capability.Tombstones))
            jobs.Add(new CaptureJob("tombstones", CaptureKind.Tombstones, "dumps/tombstones/tombstones.json",
                new ShizukuCall("tombstones.export")));

        if (capabilities.Has(Capability.AnrTraces))
            jobs.Add(new CaptureJob("anr", CaptureKind.Anr, "dumps/anr/traces.txt",
                new ShizukuCall("anr.export")));

        return new CapturePlan(jobs);
    }
}
