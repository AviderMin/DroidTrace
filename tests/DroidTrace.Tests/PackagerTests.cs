using System.IO.Compression;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Packager;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Tests;

[TestClass]
public sealed class PackagerTests
{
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
    public async Task ZipPackager_PreservesStructureAndContent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dt_pkg_{Guid.NewGuid():N}");
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        await File.WriteAllTextAsync(Path.Combine(logs, "logcat_all.txt"), "hello from device");
        var zipPath = Path.Combine(root, "out.zip");

        try
        {
            var packager = new ZipPackager();
            var textEntries = new Dictionary<string, string> { ["summary.md"] = "# report" };
            await packager.PackageAsync(root, zipPath, textEntries);

            Assert.IsTrue(File.Exists(zipPath));
            using var archive = ZipFile.OpenRead(zipPath);
            var names = archive.Entries.Select(e => e.FullName).ToArray();
            CollectionAssert.Contains(names, "summary.md");
            CollectionAssert.Contains(names, "logs/logcat_all.txt");

            var logEntry = archive.GetEntry("logs/logcat_all.txt")!;
            using var reader = new StreamReader(logEntry.Open());
            var content = await reader.ReadToEndAsync();
            StringAssert.Contains(content, "hello from device");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task ZipPackager_DoesNotOverwriteExistingFile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dt_pkg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "x");
        var zipPath = Path.Combine(root, "out.zip");

        try
        {
            var packager = new ZipPackager();
            await packager.PackageAsync(root, zipPath, null);
            // 目标已存在时再次打包应抛 IOException，而不是静默覆盖（数据销毁防护）。
            await Assert.ThrowsExactlyAsync<IOException>(() => packager.PackageAsync(root, zipPath, null));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void ManifestBuilder_ResolvesAppVersionFromAssembly()
    {
        var manifest = ManifestBuilder.Build(
            device: null,
            mode: CaptureMode.Adb,
            startedAt: DateTimeOffset.UtcNow,
            stoppedAt: DateTimeOffset.UtcNow,
            capabilities: Array.Empty<Capability>(),
            files: Array.Empty<ManifestFile>());

        // 不锁死具体版本号：应等于程序集版本（避免每次发版都要改测试）。
        var expected = typeof(ManifestBuilder).Assembly.GetName().Version!.ToString(3);
        Assert.AreEqual(expected, manifest.AppVersion);
    }
}
