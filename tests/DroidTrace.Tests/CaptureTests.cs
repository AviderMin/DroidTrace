using System.Text;
using DroidTrace.Core.Capture;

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
}
