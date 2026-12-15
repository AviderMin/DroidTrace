using System.Globalization;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Capture;

/// <summary>解析 logcat -v threadtime 行。仅用于 UI 预览与异常扫描，原始行始终落盘。</summary>
public static class LogcatParser
{
    private static readonly Regex ThreadTime = new(
        @"^(?<mon>\d{2})-(?<day>\d{2})\s+(?<h>\d{2}):(?<m>\d{2}):(?<s>\d{2})\.(?<ms>\d+)\s+" +
        @"(?<pid>\d+)\s+(?<tid>\d+)\s+(?<lvl>[VDIWEFAS])\s+(?<tag>[^:]*?)\s*:\s(?<msg>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    public static LogEntry? ParseThreadTime(string line, int? year = null)
    {
        if (string.IsNullOrEmpty(line))
            return null;

        Match match;
        try
        {
            match = ThreadTime.Match(line);
        }
        catch (RegexMatchTimeoutException)
        {
            // 超长/畸形行导致正则超时：视为不匹配，避免中断实时日志泵
            return null;
        }
        if (!match.Success)
            return null;

        var g = match.Groups;
        var y = year ?? DateTimeOffset.Now.Year;
        var msText = g["ms"].Value;
        if (!int.TryParse(msText.Length >= 3 ? msText[..3] : msText.PadRight(3, '0'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms)
            || !int.TryParse(g["mon"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var mon)
            || !int.TryParse(g["day"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var day)
            || !int.TryParse(g["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(g["m"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute)
            || !int.TryParse(g["s"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var second))
        {
            return null;
        }

        DateTimeOffset ts;
        try
        {
            var dt = new DateTime(y, mon, day, hour, minute, second, ms, DateTimeKind.Local);
            // logcat 无年份时按当前年推断：若得到未来日期（跨年），实际是去年
            if (year is null && new DateTimeOffset(dt) > DateTimeOffset.Now.AddDays(1))
                dt = new DateTime(y - 1, mon, day, hour, minute, second, ms, DateTimeKind.Local);
            ts = new DateTimeOffset(dt);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        if (!int.TryParse(g["pid"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
            || !int.TryParse(g["tid"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tid))
        {
            return null;
        }

        return new LogEntry(
            ts,
            pid,
            tid,
            g["lvl"].Value,
            g["tag"].Value.Trim(),
            g["msg"].Value,
            line);
    }
}
