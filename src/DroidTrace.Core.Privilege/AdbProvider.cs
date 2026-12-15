using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Privilege;

/// <summary>标准 ADB（uid=2000）采集提供者。</summary>
public sealed class AdbProvider : ICaptureProvider
{
    private readonly AdbClient _client;
    private readonly int _transportId;

    public AdbProvider(AdbClient client, int transportId)
    {
        _client = client;
        _transportId = transportId;
    }

    public CaptureMode Mode => CaptureMode.Adb;

    public async Task<CaptureCapabilities> ProbeAsync(CancellationToken ct = default)
    {
        var facts = await CapabilityProbe.DetectAsync(_client, _transportId, ct).ConfigureAwait(false);
        return CapabilityMatrix.Build(CaptureMode.Adb, facts);
    }

    public CapturePlan BuildPlan(CaptureCapabilities capabilities)
    {
        var jobs = new List<CaptureJob>();

        if (capabilities.Has(Capability.LogcatAllBuffers))
            jobs.Add(new CaptureJob("logcat_all", CaptureKind.LogcatAll, "logs/logcat_all.txt",
                new ExecOutCommand("logcat -b all -v threadtime")));

        if (capabilities.Has(Capability.LogcatCrash))
            jobs.Add(new CaptureJob("logcat_crash", CaptureKind.LogcatCrash, "logs/logcat_crash.txt",
                new ExecOutCommand("logcat -b crash -v threadtime")));

        if (capabilities.Has(Capability.SelinuxAvc))
            jobs.Add(new CaptureJob("selinux_avc", CaptureKind.SelinuxAvc, "logs/selinux_avc.txt",
                new ExecOutCommand("logcat -b all -d -v brief -s avc")));

        if (capabilities.Has(Capability.SystemSnapshot))
        {
            jobs.Add(new CaptureJob("props", CaptureKind.Props, "dumps/props.txt",
                new ExecOutCommand("getprop")));
            jobs.Add(new CaptureJob("dumpsys_summary", CaptureKind.DumpsysSummary, "dumps/dumpsys_summary.txt",
                new ExecOutCommand("sh -c 'dumpsys meminfo; dumpsys gfxinfo; dumpsys battery; dumpsys activity; dumpsys package d'")));
        }

        if (capabilities.Has(Capability.Dropbox))
            jobs.Add(new CaptureJob("dropbox", CaptureKind.Dropbox, "dumps/dropbox.txt",
                new ShellCommand("dumpsys dropbox --print")));

        if (capabilities.Has(Capability.Bugreport))
            jobs.Add(new CaptureJob("bugreport", CaptureKind.Bugreport, "dumps/bugreport.txt",
                new ExecOutCommand("bugreport")));

        if (capabilities.Has(Capability.LogcatRadio))
            jobs.Add(new CaptureJob("logcat_radio", CaptureKind.Other, "logs/logcat_radio.txt",
                new ExecOutCommand("logcat -b radio -v threadtime")));

        if (capabilities.Has(Capability.PerfTelemetry))
            jobs.Add(new CaptureJob("perf_metrics", CaptureKind.PerfMetrics, "perf/perf_metrics.csv",
                new PerfStreamCommand(UseRoot: false)));

        return new CapturePlan(jobs);
    }
}
