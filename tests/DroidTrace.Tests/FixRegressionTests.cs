using System.IO.Compression;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Packager;

namespace DroidTrace.Tests;

/// <summary>针对本轮审查修复的回归测试：确保已修缺陷在将来被改回时能失败。</summary>
[TestClass]
public sealed class FixRegressionTests
{
    [TestMethod]
    public void Redactor_MasksIpv6CountryCodePhoneLowercaseBearerAndJwt()
    {
        var out1 = Redactor.Redact("tel +8613800138000 ip 2001:db8::1");
        Assert.DoesNotContain("13800138000", out1);
        Assert.DoesNotContain("2001:db8::1", out1);
        StringAssert.Contains(out1, "[PHONE]");
        StringAssert.Contains(out1, "[IP]");

        Assert.IsFalse(Redactor.Redact("bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijklmnop").Contains("eyJhbGciOiJIUzI1NiJ9", StringComparison.Ordinal));
        StringAssert.Contains(Redactor.Redact("token=abcd1234efgh"), "[TOKEN]");
    }

    [TestMethod]
    public void Redactor_MasksOaid_Uuid()
    {
        var output = Redactor.Redact("oaid 550e8400-e29b-41d4-a716-446655440000 done");
        Assert.DoesNotContain("550e8400-e29b-41d4-a716-446655440000", output);
        StringAssert.Contains(output, "[OAID]");
    }

    [TestMethod]
    public async Task ZipPackager_RedactsTextWithoutExtension()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dt_rg_{Guid.NewGuid():N}");
        var dumps = Path.Combine(root, "dumps");
        Directory.CreateDirectory(dumps);
        await File.WriteAllTextAsync(Path.Combine(dumps, "dumpsys"), "phone 13800138000 serial ABCDEF");
        var zipPath = Path.Combine(root, "out.zip");
        try
        {
            // 不传 options：默认应为脱敏（fail-safe）
            await new ZipPackager().PackageAsync(root, zipPath, null);
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.GetEntry("dumps/dumpsys");
            Assert.IsNotNull(entry, "无扩展名文本应作为条目存在");
            using var reader = new StreamReader(entry!.Open());
            var content = await reader.ReadToEndAsync();
            Assert.DoesNotContain("13800138000", content);
            StringAssert.Contains(content, "[PHONE]");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task Manifest_RedactedHashMatchesPackagedEntry()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dt_rg_{Guid.NewGuid():N}");
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        var relative = "logs/logcat.txt";
        var full = Path.Combine(logs, "logcat.txt");
        var raw = "phone 13800138000 here";
        await File.WriteAllTextAsync(full, raw);
        var options = new RedactionOptions();
        try
        {
            var mf = await ManifestBuilder.DescribeFileAsync(relative, full, options);
            Assert.IsTrue(mf.SizeBytes < raw.Length, "脱敏后应更短");

            var zipPath = Path.Combine(root, "out.zip");
            await new ZipPackager(options).PackageAsync(root, zipPath, null);
            using var archive = ZipFile.OpenRead(zipPath);
            var entry = archive.GetEntry(relative);
            Assert.IsNotNull(entry);
            Assert.AreEqual(entry!.Length, mf.SizeBytes, "manifest 记录的大小应与 ZIP 内实际条目一致");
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
