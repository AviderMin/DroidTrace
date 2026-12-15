using System.IO.Compression;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Packager;

namespace DroidTrace.Tests;

/// <summary>针对本轮审查修复的回归测试：确保已修缺陷在将来被改回时能失败。</summary>
[TestClass]
public sealed class FixRegressionTests
{
    [TestMethod]
    public async Task ZipPackager_PreservesTextContentAsIs()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dt_rg_{Guid.NewGuid():N}");
        var dumps = Path.Combine(root, "dumps");
        Directory.CreateDirectory(dumps);
        await File.WriteAllTextAsync(Path.Combine(dumps, "dumpsys"), "phone 13800138000 serial ABCDEF");
        var zipPath = Path.Combine(root, "out.zip");
        try
        {
            await new ZipPackager().PackageAsync(root, zipPath, null);
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.GetEntry("dumps/dumpsys");
            Assert.IsNotNull(entry, "无扩展名文本应作为条目存在");
            using var reader = new StreamReader(entry!.Open());
            var content = await reader.ReadToEndAsync();
            // 脱敏功能已删除：内容应原样保留。
            StringAssert.Contains(content, "13800138000");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ChannelFileWriter_Backpressure_WritesEveryByte()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dt_rg_{Guid.NewGuid():N}.bin");
        try
        {
            const int chunks = 500;
            const int chunkSize = 512;
            await using (var writer = new ChannelFileWriter(path, capacityChunks: 2))
            {
                var chunk = new byte[chunkSize];
                for (var i = 0; i < chunks; i++)
                    await writer.EnqueueAsync(chunk);
            }
            Assert.AreEqual((long)chunks * chunkSize, new FileInfo(path).Length);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestMethod]
    public void PerfMetrics_NaN_IsFilteredAndDoesNotPoisonStats()
    {
        const string line =
            "PERF|ts=1700000000000|fps=NaN|fps_src=x|cpu=|gpu=|gpu_max=|gpu_busy=|gpu_src=|ddr=|ddr_max=|ddr_unit=|ddr_src=";
        var sample = PerfMetricsParser.ParseLine(line, 1);
        Assert.IsNotNull(sample);
        Assert.IsNull(sample!.Fps, "NaN 应被过滤为 null");

        var stats = PerfMetricsCsv.Summarize(new[] { sample });
        Assert.IsNull(stats.AvgFps);
        Assert.IsNull(stats.MinFps);
    }
}
