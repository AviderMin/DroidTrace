using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Packager;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Tests;

[TestClass]
public sealed class PerfMetricsTests
{
    [TestMethod]
    public void SamplerScript_ContainsNoEmbeddedSingleQuotes()
    {
        Assert.IsFalse(PerfSamplerScript.SampleBody.Contains('\'', StringComparison.Ordinal));

        foreach (var cmd in new[]
        {
            PerfSamplerScript.BuildSingleShotCommand(true),
            PerfSamplerScript.BuildSingleShotCommand(false),
            PerfSamplerScript.BuildStreamCommand(true, 1),
            PerfSamplerScript.BuildStreamCommand(false, 2),
        })
        {
            Assert.AreEqual(2, cmd.Count(c => c == '\''), $"Command had unexpected single quotes: {cmd}");
        }
    }

    [TestMethod]
    public void ParseLine_QualcommMtkAndPartialOutputs_NormalizeUnits()
    {
        Assert.IsNull(PerfMetricsParser.ParseLine("arbitrary logcat line"));

        const string qcomLine =
            "PERF|ts=1797265311083|fps=118.4|fps_src=drm_sde|" +
            "cpu=policy0:0-1-2-3:1075200:1804800,policy4:4-5-6:2419200:2419200,policy7:7:844800:3187200|" +
            "gpu=305000000|gpu_max=670000000|gpu_busy=19 %|gpu_src=kgsl|" +
            "ddr=5931|ddr_max=10437|ddr_unit=MB/s|ddr_src=qcom_ddr_bw";

        var qcom = PerfMetricsParser.ParseLine(qcomLine, seq: 1);
        Assert.IsNotNull(qcom);
        Assert.AreEqual(1, qcom.Seq);
        Assert.AreEqual(118.4, qcom.Fps);
        Assert.AreEqual("drm_sde", qcom.FpsSource);
        Assert.AreEqual(3, qcom.CpuClusters.Count);
        Assert.AreEqual("C0-3", qcom.CpuClusters[0].Label);
        Assert.AreEqual(1075, qcom.CpuClusters[0].CurrentMhz);
        Assert.AreEqual(1805, qcom.CpuClusters[0].MaxMhz);
        Assert.AreEqual("C4-6", qcom.CpuClusters[1].Label);
        Assert.AreEqual(2419, qcom.CpuClusters[1].CurrentMhz);
        Assert.AreEqual("C7", qcom.CpuClusters[2].Label);
        Assert.AreEqual(845, qcom.CpuClusters[2].CurrentMhz);
        Assert.AreEqual(3187, qcom.CpuClusters[2].MaxMhz);
        Assert.AreEqual(305, qcom.GpuMhz);
        Assert.AreEqual(670, qcom.GpuMaxMhz);
        Assert.AreEqual(19, qcom.GpuBusyPercent);
        Assert.AreEqual(5931d, qcom.DdrValue);
        Assert.AreEqual("MB/s", qcom.DdrUnit);

        const string mtkLine =
            "PERF|ts=1797265312|fps=60.0|fps_src=mtk_fpsgo|" +
            "cpu=policy0:0-3:1200000:2000000|" +
            "gpu=725000|gpu_max=900000|gpu_busy=42|gpu_src=mali|" +
            "ddr=2092000|ddr_max=3200000|ddr_unit=MHz|ddr_src=bus_dcvs_ddr";

        var mtk = PerfMetricsParser.ParseLine(mtkLine, seq: 2);
        Assert.IsNotNull(mtk);
        Assert.AreEqual(60.0, mtk.Fps);
        Assert.AreEqual(725, mtk.GpuMhz);
        Assert.AreEqual(900, mtk.GpuMaxMhz);
        Assert.AreEqual(42, mtk.GpuBusyPercent);
        Assert.AreEqual(2092d, mtk.DdrValue);
        Assert.AreEqual(3200d, mtk.DdrMaxValue);
        Assert.AreEqual("MHz", mtk.DdrUnit);

        const string partialLine =
            "PERF|ts=1797265313|fps=|fps_src=|cpu=policy0:0-1-2-3:1804800:1804800|gpu=|gpu_max=|gpu_busy=|gpu_src=|ddr=|ddr_max=|ddr_unit=|ddr_src=";

        var partial = PerfMetricsParser.ParseLine(partialLine, seq: 3);
        Assert.IsNotNull(partial);
        Assert.IsNull(partial.Fps);
        Assert.IsNull(partial.GpuMhz);
        Assert.IsNull(partial.DdrValue);
        Assert.AreEqual(1, partial.CpuClusters.Count);
        Assert.AreEqual(1805, partial.CpuClusters[0].CurrentMhz);
    }

    [TestMethod]
    public void CsvRoundTripAndSummarize_PreservesStatsAccurately()
    {
        var t0 = new DateTimeOffset(2026, 12, 15, 0, 20, 0, TimeSpan.FromHours(8));
        var s1 = new PerfSample(
            1, t0, 60.0, "drm_sde",
            [new CpuClusterFreq("policy0", "0-3", 1000, 1805)],
            300, 670, 20, "kgsl", 1000, "MHz", 3200, "bus_dcvs_ddr");
        var s2 = new PerfSample(
            2, t0.AddSeconds(1), 120.0, "drm_sde",
            [new CpuClusterFreq("policy0", "0-3", 1600, 1805)],
            500, 670, 50, "kgsl", 2000, "MHz", 3200, "bus_dcvs_ddr");

        var csvPath = Path.Combine(Path.GetTempPath(), $"droidtrace_perf_{Guid.NewGuid():N}.csv");
        try
        {
            File.WriteAllLines(csvPath,
            [
                PerfMetricsCsv.Header,
                PerfMetricsCsv.FormatRow(s1, t0),
                PerfMetricsCsv.FormatRow(s2, t0),
            ]);

            var stats = PerfMetricsCsv.ReadStats(csvPath);
            Assert.AreEqual(2, stats.SampleCount);
            Assert.AreEqual(90.0, stats.AvgFps);
            Assert.AreEqual(60.0, stats.MinFps);
            Assert.AreEqual(120.0, stats.MaxFps);
            Assert.AreEqual(400, stats.AvgGpuMhz);
            Assert.AreEqual(500, stats.PeakGpuMhz);
            Assert.AreEqual(1500d, stats.AvgDdr);
            Assert.AreEqual(2000d, stats.PeakDdr);
            Assert.AreEqual("MHz", stats.DdrUnit);
            Assert.AreEqual(1, stats.CpuClusters.Count);
            Assert.AreEqual("C0-3", stats.CpuClusters[0].Label);
            Assert.AreEqual(1300, stats.CpuClusters[0].AvgMhz);
            Assert.AreEqual(1600, stats.CpuClusters[0].PeakMhz);
            Assert.AreEqual(1805, stats.CpuClusters[0].MaxMhz);
        }
        finally
        {
            try { File.Delete(csvPath); } catch { }
        }
    }

    [TestMethod]
    public void ParseLine_ReadsHardwareFrequencyTiers()
    {
        const string line =
            "PERF|ts=1700000000000|fps=60|fps_src=x|cpu=policy0:0-3:1000000:1800000:300000-1000000-1800000|" +
            "gpu=305000000|gpu_max=670000000|gpu_busy=1|gpu_src=kgsl|gpu_avail=305000000-670000000|" +
            "ddr=5931|ddr_max=10437|ddr_unit=MB/s|ddr_src=x|ddr_avail=2000-5931-10437";

        var sample = PerfMetricsParser.ParseLine(line);
        Assert.IsNotNull(sample);

        Assert.HasCount(1, sample!.CpuClusters);
        CollectionAssert.AreEqual(new[] { 300, 1000, 1800 }, sample.CpuClusters[0].AvailableMhz!.ToArray());
        CollectionAssert.AreEqual(new[] { 305, 670 }, sample.GpuAvailableMhz!.ToArray());
        CollectionAssert.AreEqual(new[] { 2000, 5931, 10437 }, sample.DdrAvailableMhz!.ToArray());
    }

    [TestMethod]
    public void ProvidersAndPresets_IncludePerfMetricsJob()
    {
        var client = new AdbClient();

        var adbPlan = new AdbProvider(client, 1)
            .BuildPlan(CapabilityMatrix.Build(CaptureMode.Adb, new DevicePrivilegeFacts(false)));
        var adbPerf = adbPlan.Jobs.Single(j => j.Id == "perf_metrics");
        Assert.AreEqual(CaptureKind.PerfMetrics, adbPerf.Kind);
        Assert.AreEqual("perf/perf_metrics.csv", adbPerf.RelativePath);
        Assert.IsFalse(((PerfStreamCommand)adbPerf.Source).UseRoot);

        var rootPlan = new AdbSuProvider(client, 1)
            .BuildPlan(CapabilityMatrix.Build(CaptureMode.Root, new DevicePrivilegeFacts(true)));
        var rootPerfJobs = rootPlan.Jobs.Where(j => j.Id == "perf_metrics").ToArray();
        Assert.AreEqual(1, rootPerfJobs.Length);
        Assert.IsTrue(((PerfStreamCommand)rootPerfJobs[0].Source).UseRoot);

        Assert.IsTrue(CapturePresetFilter.Apply(rootPlan, CapturePreset.MaxCapability).Jobs.Any(j => j.Id == "perf_metrics"));
        Assert.IsTrue(CapturePresetFilter.Apply(rootPlan, CapturePreset.AppCrash).Jobs.Any(j => j.Id == "perf_metrics"));
        Assert.IsTrue(CapturePresetFilter.Apply(rootPlan, CapturePreset.SystemDiagnosis).Jobs.Any(j => j.Id == "perf_metrics"));
    }

    [TestMethod]
    public void SummaryBuilder_RendersPerfStatsSectionWhenPresent()
    {
        var summary = new CaptureSummary
        {
            Title = "Test Report",
            Mode = CaptureMode.Root,
            Device = new DeviceSummary("22021211RC", "Xiaomi", "17", 36, "OS", "5.10", "SN1"),
            StartedAt = DateTimeOffset.Now.AddSeconds(-10),
            StoppedAt = DateTimeOffset.Now,
            PerfStats = new PerfStats(
                10,
                118.4, 92.0, 120.0,
                420, 670,
                4200, 6881, "MB/s",
                [new CpuClusterStats("C0-3", 1200, 1805, 1805)]),
        };

        var md = SummaryBuilder.Build(summary);
        Assert.IsTrue(md.Contains("## 性能采样摘要（FPS / CPU / GPU / DDR）", StringComparison.Ordinal));
        Assert.IsTrue(md.Contains("118.4", StringComparison.Ordinal));
        Assert.IsTrue(md.Contains("670", StringComparison.Ordinal));
        Assert.IsTrue(md.Contains("C0-3", StringComparison.Ordinal));
    }
}
