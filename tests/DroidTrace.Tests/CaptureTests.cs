using System.Text;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Tests;

[TestClass]
public sealed class CaptureTests
{
    [TestMethod]
    public void RingBuffer_KeepsNewestItems()
    {
        var ring = new RingBuffer<int>(3);
        foreach (var i in new[] { 1, 2, 3, 4, 5 })
            ring.Add(i);

        Assert.AreEqual(3, ring.Count);
        CollectionAssert.AreEqual(new[] { 3, 4, 5 }, ring.Snapshot());
    }

    [TestMethod]
    public void RingBuffer_ZeroCapacityThrows() => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RingBuffer<int>(0));

    [TestMethod]
    public void LogcatParser_ParsesThreadTimeLine()
    {
        var entry = LogcatParser.ParseThreadTime("12-14 21:03:11.123  1234  5678 E AndroidRuntime: FATAL EXCEPTION: main", 2025);
        Assert.IsNotNull(entry);
        Assert.AreEqual(1234, entry!.Pid);
        Assert.AreEqual(5678, entry.Tid);
        Assert.AreEqual("E", entry.Level);
        Assert.AreEqual("AndroidRuntime", entry.Tag);
        Assert.AreEqual("FATAL EXCEPTION: main", entry.Message);
        Assert.AreEqual(2025, entry.Timestamp.Year);
        Assert.AreEqual(123, entry.Timestamp.Millisecond);
    }

    [TestMethod]
    public void LogcatParser_ReturnsNullForNonMatching()
        => Assert.IsNull(LogcatParser.ParseThreadTime("--------- beginning of main"));

    [TestMethod]
    public void MalformedLongLine_DoesNotThrow()
    {
        var longLine = new string('a', 2 * 1024 * 1024);
        Assert.IsNull(LogcatParser.ParseThreadTime(longLine));
        Assert.AreEqual(0, new AnomalyWatcher().Scan(longLine).Count);

        // 结构匹配但 pid 溢出 int 的行应被 TryParse 拦下，返回 null 而非抛异常
        var overflowPid = "12-14 21:03:11.123  " + new string('9', 20) + "  5678 E Tag: msg";
        Assert.IsNull(LogcatParser.ParseThreadTime(overflowPid));
    }

    [TestMethod]
    public void AnomalyWatcher_DetectsAndCounts()
    {
        var watcher = new AnomalyWatcher();
        Assert.AreEqual(0, watcher.Scan("I/ActivityManager: normal line").Count);
        Assert.AreEqual(1, watcher.Scan("E/AndroidRuntime: FATAL EXCEPTION: main").Count);
        Assert.AreEqual(1, watcher.Scan("ANR in com.example.app").Count);
        Assert.IsTrue(watcher.TotalHits >= 2);
        Assert.AreEqual(AnomalyKind.FatalException, watcher.Scan("FATAL EXCEPTION")[0].Kind);
    }

    [TestMethod]
    public void ClockAlignment_MapsMonotonicToWall()
    {
        var align = ClockAlignment.Create(wallClockMs: 1_700_000_000_000, monotonicMs: 1_000);
        Assert.AreEqual(1_699_999_999_000, align.OffsetMs);
        Assert.AreEqual(1_700_000_005_000, align.ToWallClock(6_000));
    }

    [TestMethod]
    public void TimelineMarker_ComputesElapsed()
    {
        var start = DateTimeOffset.Parse("2025-12-14T21:00:00+08:00");
        var mgr = new TimelineMarkerManager(start, startMonotonicMs: 10_000);
        var marker = mgr.Mark("点击设置后闪退", currentMonotonicMs: 52_000);
        Assert.AreEqual(TimeSpan.FromSeconds(42), marker.Elapsed);
        Assert.AreEqual(start.AddSeconds(42), marker.WallClock);
        Assert.AreEqual(1, mgr.Snapshot().Count);
    }

    [TestMethod]
    public async Task ChannelFileWriter_WritesAllBytes()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dt_{Guid.NewGuid():N}.txt");
        try
        {
            await using (var writer = new ChannelFileWriter(path))
            {
                await writer.EnqueueAsync(Encoding.UTF8.GetBytes("hello "));
                await writer.EnqueueAsync(Encoding.UTF8.GetBytes("world"));
                await writer.CompleteAsync();
            }
            Assert.AreEqual("hello world", await File.ReadAllTextAsync(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [TestMethod]
    public void CaptureFormat_FormatsBytesAndElapsed()
    {
        Assert.AreEqual("0 B", CaptureFormat.Bytes(0));
        Assert.AreEqual("2.0 KB", CaptureFormat.Bytes(2048));
        Assert.AreEqual("1.5 MB", CaptureFormat.Bytes((long)(1.5 * 1024 * 1024)));
        Assert.AreEqual("01:05", CaptureFormat.Elapsed(65));
        Assert.AreEqual("00:00", CaptureFormat.Elapsed(0));
    }

    [TestMethod]
    public void CapturePresetFilter_MaxCapabilityKeepsAllJobs()
    {
        var plan = BuildSamplePlan();
        var applied = CapturePresetFilter.Apply(plan, CapturePreset.MaxCapability);
        Assert.AreSame(plan, applied);
    }

    [TestMethod]
    public void CapturePresetFilter_FiltersAppCrashAndSystemDiagnosis()
    {
        var plan = BuildSamplePlan();

        var appCrash = CapturePresetFilter.Apply(plan, CapturePreset.AppCrash);
        CollectionAssert.AreEquivalent(
            new[] { "logcat", "crash", "props", "anr", "tombstones", "dropbox" },
            appCrash.Jobs.Select(j => j.Id).ToArray());

        var sysDiag = CapturePresetFilter.Apply(plan, CapturePreset.SystemDiagnosis);
        CollectionAssert.AreEquivalent(
            new[] { "logcat", "kernel", "selinux", "props", "dumpsys" },
            sysDiag.Jobs.Select(j => j.Id).ToArray());
    }

    [TestMethod]
    public void CapturePresetFilter_FallsBackToOriginalWhenNoJobsMatch()
    {
        var plan = new CapturePlan(new[]
        {
            new CaptureJob("bugreport", CaptureKind.Bugreport, "dumps/bugreport.zip", new ExecOutCommand("bugreportz")),
        });

        var applied = CapturePresetFilter.Apply(plan, CapturePreset.AppCrash);
        Assert.AreSame(plan, applied);
    }

    private static CapturePlan BuildSamplePlan()
    {
        var src = new ExecOutCommand("echo ok");
        return new CapturePlan(new[]
        {
            new CaptureJob("logcat", CaptureKind.LogcatAll, "logs/logcat_all.txt", src),
            new CaptureJob("crash", CaptureKind.LogcatCrash, "logs/logcat_crash.txt", src),
            new CaptureJob("kernel", CaptureKind.KernelLog, "logs/kernel_dmesg.txt", src),
            new CaptureJob("selinux", CaptureKind.SelinuxAvc, "logs/selinux_avc.txt", src),
            new CaptureJob("props", CaptureKind.Props, "dumps/props.txt", src),
            new CaptureJob("dumpsys", CaptureKind.DumpsysSummary, "dumps/dumpsys_summary.txt", src),
            new CaptureJob("anr", CaptureKind.Anr, "dumps/anr", src),
            new CaptureJob("tombstones", CaptureKind.Tombstones, "dumps/tombstones", src),
            new CaptureJob("dropbox", CaptureKind.Dropbox, "dumps/dropbox.txt", src),
            new CaptureJob("bugreport", CaptureKind.Bugreport, "dumps/bugreport.zip", src),
        });
    }
}
