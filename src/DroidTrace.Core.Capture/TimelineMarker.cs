namespace DroidTrace.Core.Capture;

/// <summary>复现瞬间打点：时间戳 + 可选高清截图，最终写入 summary.md。</summary>
public sealed record TimelineMarker(
    TimeSpan Elapsed,
    DateTimeOffset WallClock,
    string Label,
    string? ScreenshotPath);

/// <summary>打点管理，按相对开始时刻的用时记录。</summary>
public sealed class TimelineMarkerManager
{
    private readonly List<TimelineMarker> _markers = new();
    private readonly object _gate = new();
    private readonly DateTimeOffset _startWall;
    private readonly long _startMonotonicMs;

    public TimelineMarkerManager(DateTimeOffset startWall, long startMonotonicMs)
    {
        _startWall = startWall;
        _startMonotonicMs = startMonotonicMs;
    }

    public TimelineMarker Mark(string label, long currentMonotonicMs, string? screenshotPath = null)
    {
        var elapsed = TimeSpan.FromMilliseconds(Math.Max(0, currentMonotonicMs - _startMonotonicMs));
        var marker = new TimelineMarker(elapsed, _startWall + elapsed, label, screenshotPath);
        lock (_gate) _markers.Add(marker);
        return marker;
    }

    public IReadOnlyList<TimelineMarker> Snapshot()
    {
        lock (_gate) return _markers.ToArray();
    }
}
