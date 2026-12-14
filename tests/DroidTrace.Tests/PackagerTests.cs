using System.IO.Compression;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Packager;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Tests;

[TestClass]
public sealed class PackagerTests
{
    [TestMethod]
    public void Redactor_MasksSensitiveFields()
    {
        var input = "call 13800138000 ip 8.8.8.8 imei 123456789012345 token Bearer abc.DEF-123";
        var output = Redactor.Redact(input);
        StringAssert.Contains(output, "[PHONE]");
        StringAssert.Contains(output, "[IP]");
        StringAssert.Contains(output, "[IMEI]");
        StringAssert.Contains(output, "[TOKEN]");
        Assert.DoesNotContain("13800138000", output);
        Assert.DoesNotContain("8.8.8.8", output);
    }

    [TestMethod]
    public void Redactor_KeepsPrivateIps()
    {
        var output = Redactor.Redact("connect to 192.168.1.10 and 10.0.0.5");
        StringAssert.Contains(output, "192.168.1.10");
        StringAssert.Contains(output, "10.0.0.5");
    }

    [TestMethod]
    public void SummaryBuilder_ContainsMarkersAndDevice()
    {
        var summary = new CaptureSummary
        {
            Title = "测试报告",
            Mode = CaptureMode.Root,
            Device = new DeviceSummary("Pixel 7", "Google", "14", 34, "UQ1A", "5.15", "ABC123"),
            StartedAt = DateTimeOffset.Parse("2025-12-14T21:00:00+08:00"),
            StoppedAt = DateTimeOffset.Parse("2025-12-14T21:01:00+08:00"),
            Markers = new[]
            {
                new TimelineMarker(TimeSpan.FromSeconds(42), DateTimeOffset.Now, "点击设置后闪退", null),
            },
            AnomalyCount = 3,
        };
        var md = SummaryBuilder.Build(summary);
        StringAssert.Contains(md, "测试报告");
        StringAssert.Contains(md, "00:42");
        StringAssert.Contains(md, "点击设置后闪退");
        StringAssert.Contains(md, "ROOT");
        StringAssert.Contains(md, "Pixel 7");
    }

    [TestMethod]
    public async Task ZipPackager_RedactsAndPreservesStructure()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dt_pkg_{Guid.NewGuid():N}");
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        await File.WriteAllTextAsync(Path.Combine(logs, "logcat_all.txt"), "call 13800138000 from 8.8.8.8");
        var zipPath = Path.Combine(root, "out.zip");

        try
        {
            var packager = new ZipPackager(RedactionOptions.All);
            var textEntries = new Dictionary<string, string> { ["summary.md"] = "# report\nphone 13800138000" };
            await packager.PackageAsync(root, zipPath, textEntries);

            Assert.IsTrue(File.Exists(zipPath));
            using var archive = ZipFile.OpenRead(zipPath);
            var names = archive.Entries.Select(e => e.FullName).ToArray();
            CollectionAssert.Contains(names, "summary.md");
            CollectionAssert.Contains(names, "logs/logcat_all.txt");

            var logEntry = archive.GetEntry("logs/logcat_all.txt")!;
            using var reader = new StreamReader(logEntry.Open());
            var content = await reader.ReadToEndAsync();
            Assert.DoesNotContain("13800138000", content);
            StringAssert.Contains(content, "[PHONE]");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
