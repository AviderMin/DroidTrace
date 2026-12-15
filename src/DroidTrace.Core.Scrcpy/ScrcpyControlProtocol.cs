using System.Buffers.Binary;
using System.Text;

namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// scrcpy 5.1 控制 socket 二进制报文编码器（Big-Endian）。
/// 字节布局与 <c>com.genymobile.scrcpy.control.ControlMessageReader</c> 逐字段一致。
/// </summary>
public static class ScrcpyControlProtocol
{
    public const byte TypeInjectKeycode = 0;
    public const byte TypeInjectText = 1;
    public const byte TypeInjectTouchEvent = 2;
    public const byte TypeInjectScrollEvent = 3;
    public const byte TypeBackOrScreenOn = 4;
    public const byte TypeExpandNotificationPanel = 5;
    public const byte TypeExpandSettingsPanel = 6;
    public const byte TypeCollapsePanels = 7;
    public const byte TypeGetClipboard = 8;
    public const byte TypeSetClipboard = 9;
    public const byte TypeSetDisplayPower = 10;
    public const byte TypeRotateDevice = 11;

    public const byte KeyActionDown = 0;
    public const byte KeyActionUp = 1;

    public const byte MotionActionDown = 0;
    public const byte MotionActionUp = 1;
    public const byte MotionActionMove = 2;
    public const byte MotionActionCancel = 3;

    public const int MotionButtonPrimary = 1;

    /// <summary>scrcpy 鼠标指针 ID（-1）。</summary>
    public const long PointerIdMouse = -1L;

    /// <summary>scrcpy 通用手指触摸指针 ID（-2，无鼠标指针图标，适合触控/Agent 模拟手指）。</summary>
    public const long PointerIdGenericFinger = -2L;

    public const int InjectTextMaxBytes = 300;
    public const int TouchEventSize = 32;
    public const int ScrollEventSize = 21;
    public const int KeyEventSize = 14;

    /// <summary>
    /// 编码 <c>TYPE_INJECT_TOUCH_EVENT</c>（32 字节）：
    /// type(1) + action(1) + pointerId(8) + x(4) + y(4) + w(2) + h(2) + pressure(2) + actionButton(4) + buttons(4)。
    /// </summary>
    public static byte[] EncodeTouchEvent(
        byte action,
        long pointerId,
        int x,
        int y,
        int screenWidth,
        int screenHeight,
        float pressure,
        int actionButton,
        int buttons)
    {
        var buf = new byte[TouchEventSize];
        var span = buf.AsSpan();
        span[0] = TypeInjectTouchEvent;
        span[1] = action;
        BinaryPrimitives.WriteInt64BigEndian(span[2..10], pointerId);
        WritePosition(span[10..22], x, y, screenWidth, screenHeight);
        BinaryPrimitives.WriteUInt16BigEndian(span[22..24], FloatToU16FixedPoint(pressure));
        BinaryPrimitives.WriteInt32BigEndian(span[24..28], actionButton);
        BinaryPrimitives.WriteInt32BigEndian(span[28..32], buttons);
        return buf;
    }

    /// <summary>
    /// 编码 <c>TYPE_INJECT_SCROLL_EVENT</c>（21 字节）：
    /// type(1) + position(12) + hScroll(2, i16 fixed) + vScroll(2, i16 fixed) + buttons(4)。
    /// </summary>
    public static byte[] EncodeScrollEvent(
        int x,
        int y,
        int screenWidth,
        int screenHeight,
        float hScroll,
        float vScroll,
        int buttons = 0)
    {
        var buf = new byte[ScrollEventSize];
        var span = buf.AsSpan();
        span[0] = TypeInjectScrollEvent;
        WritePosition(span[1..13], x, y, screenWidth, screenHeight);
        BinaryPrimitives.WriteInt16BigEndian(span[13..15], FloatToI16FixedPoint(hScroll));
        BinaryPrimitives.WriteInt16BigEndian(span[15..17], FloatToI16FixedPoint(vScroll));
        BinaryPrimitives.WriteInt32BigEndian(span[17..21], buttons);
        return buf;
    }

    /// <summary>
    /// 编码 <c>TYPE_INJECT_KEYCODE</c>（14 字节）：
    /// type(1) + action(1) + keycode(4) + repeat(4) + metaState(4)。
    /// </summary>
    public static byte[] EncodeKeyEvent(byte action, int keyCode, int repeat = 0, int metaState = 0)
    {
        var buf = new byte[KeyEventSize];
        var span = buf.AsSpan();
        span[0] = TypeInjectKeycode;
        span[1] = action;
        BinaryPrimitives.WriteInt32BigEndian(span[2..6], keyCode);
        BinaryPrimitives.WriteInt32BigEndian(span[6..10], repeat);
        BinaryPrimitives.WriteInt32BigEndian(span[10..14], metaState);
        return buf;
    }

    /// <summary>
    /// 编码 <c>TYPE_INJECT_TEXT</c>（5 + N 字节）：type(1) + utf8Len(4) + utf8Bytes(N)。
    /// </summary>
    public static byte[] EncodeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > InjectTextMaxBytes)
            throw new ArgumentException($"单次 INJECT_TEXT 文本超过 {InjectTextMaxBytes} 字节上限。", nameof(text));

        var buf = new byte[5 + bytes.Length];
        buf[0] = TypeInjectText;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(1, 4), bytes.Length);
        bytes.CopyTo(buf, 5);
        return buf;
    }

    /// <summary>
    /// 编码 <c>TYPE_SET_CLIPBOARD</c>（14 + N 字节）：
    /// type(1) + sequence(8) + paste(1) + utf8Len(4) + utf8Bytes(N)。
    /// 支持中文及任意 Unicode 文本自动粘贴输入。
    /// </summary>
    public static byte[] EncodeSetClipboard(long sequence, bool paste, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        var buf = new byte[14 + bytes.Length];
        var span = buf.AsSpan();
        span[0] = TypeSetClipboard;
        BinaryPrimitives.WriteInt64BigEndian(span[1..9], sequence);
        span[9] = paste ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32BigEndian(span[10..14], bytes.Length);
        bytes.CopyTo(buf, 14);
        return buf;
    }

    /// <summary>编码 <c>TYPE_BACK_OR_SCREEN_ON</c>（2 字节）。</summary>
    public static byte[] EncodeBackOrScreenOn(byte action) => [TypeBackOrScreenOn, action];

    /// <summary>编码 <c>TYPE_SET_DISPLAY_POWER</c>（2 字节）。</summary>
    public static byte[] EncodeSetDisplayPower(bool on) => [TypeSetDisplayPower, on ? (byte)1 : (byte)0];

    /// <summary>编码 <c>TYPE_ROTATE_DEVICE</c>（1 字节）。</summary>
    public static byte[] EncodeRotateDevice() => [TypeRotateDevice];

    /// <summary>编码 <c>TYPE_EXPAND_NOTIFICATION_PANEL</c>（1 字节）。</summary>
    public static byte[] EncodeExpandNotificationPanel() => [TypeExpandNotificationPanel];

    /// <summary>编码 <c>TYPE_COLLAPSE_PANELS</c>（1 字节）。</summary>
    public static byte[] EncodeCollapsePanels() => [TypeCollapsePanels];

    /// <summary>将 [0, 1] 浮点映射为无符号 16 位定点数（1.0 -> 0xFFFF）。</summary>
    public static ushort FloatToU16FixedPoint(float value)
    {
        var clamped = Math.Clamp(value, 0f, 1f);
        var scaled = (uint)MathF.Round(clamped * 65536f);
        return scaled >= 0xFFFFu ? (ushort)0xFFFF : (ushort)scaled;
    }

    /// <summary>将 [-1, 1] 浮点映射为有符号 16 位定点数（1.0 -> 0x7FFF，-1.0 -> -0x8000）。</summary>
    public static short FloatToI16FixedPoint(float value)
    {
        var clamped = Math.Clamp(value, -1f, 1f);
        if (clamped >= 1f)
            return short.MaxValue;
        if (clamped <= -1f)
            return short.MinValue;
        var scaled = (int)MathF.Round(clamped * 32768f);
        return (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
    }

    private static void WritePosition(Span<byte> dest, int x, int y, int width, int height)
    {
        var w = Math.Clamp(width, 1, ushort.MaxValue);
        var h = Math.Clamp(height, 1, ushort.MaxValue);
        var cx = Math.Clamp(x, 0, w);
        var cy = Math.Clamp(y, 0, h);
        BinaryPrimitives.WriteInt32BigEndian(dest[0..4], cx);
        BinaryPrimitives.WriteInt32BigEndian(dest[4..8], cy);
        BinaryPrimitives.WriteUInt16BigEndian(dest[8..10], (ushort)w);
        BinaryPrimitives.WriteUInt16BigEndian(dest[10..12], (ushort)h);
    }
}
