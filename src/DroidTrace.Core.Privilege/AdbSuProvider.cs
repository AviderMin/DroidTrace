using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Privilege;

/// <summary>ADB su / Root（uid=0）采集提供者，可拉取内核/崩溃转储原始文件。</summary>
public sealed class AdbSuProvider : ICaptureProvider
{
    private readonly AdbClient _client;
    private readonly int _transportId;

    public AdbSuProvider(AdbClient client, int transportId)
    {
        _client = client;
        _transportId = transportId;
    }

    public CaptureMode Mode => CaptureMode.Root;

    public async Task<CaptureCapabilities> ProbeAsync(CancellationToken ct = default)
    {
        var facts = await CapabilityProbe.DetectAsync(_client, _transportId, null, ct).ConfigureAwait(false);
        return CapabilityMatrix.Build(CaptureMode.Root, facts);
    }

    public CapturePlan BuildPlan(CaptureCapabilities capabilities)
    {
        // Root 复用标准 ADB 的文本采集，再叠加 root 专属能力；性能采样升级为 root 模式以读取受限节点。
        var adbJobs = new AdbProvider(_client, _transportId).BuildPlan(capabilities).Jobs
            .Select(j => j.Id == "perf_metrics"
                ? j with { Source = new PerfStreamCommand(UseRoot: true) }
                : j)
            .ToList();
        var jobs = new List<CaptureJob>(adbJobs);

        if (capabilities.Has(Capability.KernelLog))
            jobs.Add(new CaptureJob("kernel_dmesg", CaptureKind.KernelLog, "logs/kernel_dmesg.txt",
                new ExecOutCommand("su -c dmesg")));

        if (capabilities.Has(Capability.RestartLog))
            jobs.Add(new CaptureJob("last_kmsg", CaptureKind.KernelLog, "logs/last_kmsg.txt",
                new ShellCommand("su -c 'cat /proc/last_kmsg 2>/dev/null'")));

        // tombstone / anr 为多文件目录：走 su tar 流 + PC 端 TarReader 解包（设备无 tar 时逐文件降级）。
        if (capabilities.Has(Capability.Tombstones))
            jobs.Add(new CaptureJob("tombstones", CaptureKind.Tombstones, "dumps/tombstones",
                new TarExtractCommand("/data/tombstones", "dumps/tombstones")));

        if (capabilities.Has(Capability.AnrTraces))
            jobs.Add(new CaptureJob("anr", CaptureKind.Anr, "dumps/anr",
                new TarExtractCommand("/data/anr", "dumps/anr")));

        return new CapturePlan(jobs);
    }
}
