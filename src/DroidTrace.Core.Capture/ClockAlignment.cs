namespace DroidTrace.Core.Capture;

/// <summary>
/// 设备单调时钟与墙钟的对齐。录制开始瞬间读取 date +%s.%3N 与单调时钟，
/// 得到线性偏移，从而把视频画面时刻与 logcat 时间戳精确互查。
/// </summary>
public sealed record ClockAlignment(long WallClockMs, long MonotonicMs, long OffsetMs)
{
    public static ClockAlignment Create(long wallClockMs, long monotonicMs)
        => new(wallClockMs, monotonicMs, wallClockMs - monotonicMs);

    /// <summary>把设备单调时钟毫秒映射到设备墙钟毫秒。</summary>
    public long ToWallClock(long monotonicMs) => monotonicMs + OffsetMs;
}
