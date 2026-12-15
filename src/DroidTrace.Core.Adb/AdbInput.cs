namespace DroidTrace.Core.Adb;

/// <summary>
/// Android <c>input</c> 命令构造（点按 / 滑动 / 长按 / 按键 / 文本）。
/// 用于 PC 端鼠标触控注入与 Agent phone-use。命令经 ADB shell 在设备端执行。
/// 说明：<c>input text</c> 对 ASCII 文本可靠，非 ASCII 建议改用剪贴板方案。
/// </summary>
public static class AdbInput
{
    public static string Tap(int x, int y) => $"input tap {NonNegative(x)} {NonNegative(y)}";

    public static string Swipe(int x1, int y1, int x2, int y2, int durationMs = 200)
        => $"input swipe {NonNegative(x1)} {NonNegative(y1)} {NonNegative(x2)} {NonNegative(y2)} {Math.Clamp(durationMs, 1, 10_000)}";

    /// <summary>长按 = 起点终点点按同一位置的 swipe。</summary>
    public static string LongPress(int x, int y, int durationMs = 600)
        => Swipe(x, y, x, y, durationMs);

    public static string KeyEvent(int keyCode) => $"input keyevent {keyCode}";

    /// <summary>文本注入：空格转 %s，整体单引号包裹并转义内部单引号。</summary>
    public static string Text(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var escaped = text.Replace(" ", "%s", StringComparison.Ordinal);
        return "input text " + SingleQuote(escaped);
    }

    public static string SingleQuote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    private static int NonNegative(int value) => Math.Max(0, value);
}