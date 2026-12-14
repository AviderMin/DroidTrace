namespace DroidTrace.Core.Capture;

/// <summary>纯展示格式化（可剥离单测），供 UI 控制栏复用。</summary>
public static class CaptureFormat
{
    public static string Bytes(long b) =>
        b < 1024 ? $"{b} B"
        : b < 1024 * 1024 ? $"{b / 1024.0:F1} KB"
        : $"{b / 1024.0 / 1024:F1} MB";

    public static string Elapsed(int seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}";
    }
}
