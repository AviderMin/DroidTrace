using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace DroidTrace.Core.Scrcpy;

/// <summary>scrcpy 视频流握手结果。</summary>
public sealed record ScrcpyHandshake(string DeviceName, string CodecId, int Width, int Height);

/// <summary>
/// scrcpy 视频流中的一帧。payload 为 H.264/H.265 Annex-B 码流；
/// <see cref="IsSession"/> 为 true 时表示会话头（旋转/尺寸变化），此时无 payload，仅更新宽高。
/// </summary>
public sealed record ScrcpyVideoPacket(
    long PtsMicros,
    bool IsConfig,
    bool IsKeyFrame,
    int Size,
    byte[] Payload,
    bool IsSession = false,
    int Width = 0,
    int Height = 0);

/// <summary>
/// scrcpy 5.x 视频 socket 协议解析：
/// forward 模式首 socket 先收到 1 字节 dummy(0x00)；随后 64 字节设备名、
/// 4 字节 codec id（如 "h264"）、12 字节 session 头（flags+width+height）。
/// 之后为报文：12 字节头（8 字节 pts+flags 大端；4 字节长度大端）+ 负载。
/// 标志位：bit63=session，bit62=config，bit61=key frame。
/// </summary>
public static class ScrcpyVideoProtocol
{
    public const int DeviceNameSize = 64;
    public const int PacketHeaderSize = 12;
    public const int MaxPacketBytes = 16 * 1024 * 1024;

    private const ulong SessionFlag = 1UL << 63;
    private const ulong ConfigFlag = 1UL << 62;
    private const ulong KeyFrameFlag = 1UL << 61;
    private const ulong PtsMask = 0x1FFFFFFFFFFFFFFFUL;

    public static bool IsSessionHeader(ReadOnlySpan<byte> header)
        => header.Length >= PacketHeaderSize
           && (BinaryPrimitives.ReadUInt64BigEndian(header[..8]) & SessionFlag) != 0;

    /// <summary>解析 12 字节 session 头（flags 的 bit31=1，width、height 各 u32）。</summary>
    public static (int Width, int Height) ParseSessionHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < PacketHeaderSize)
            throw new ArgumentException("session 头不足 12 字节。", nameof(header));
        var flags = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
        if ((flags & 0x8000_0000u) == 0)
            throw new InvalidDataException("不是 scrcpy session 头。");
        var width = (int)BinaryPrimitives.ReadUInt32BigEndian(header[4..8]);
        var height = (int)BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
        return (width, height);
    }

    /// <summary>解析 12 字节帧头（非 session）。长度越界抛 <see cref="InvalidDataException"/>。</summary>
    public static (long PtsMicros, bool IsConfig, bool IsKeyFrame, int Size) ParseHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < PacketHeaderSize)
            throw new ArgumentException("帧头不足 12 字节。", nameof(header));

        var ptsFlags = BinaryPrimitives.ReadUInt64BigEndian(header[..8]);
        if ((ptsFlags & SessionFlag) != 0)
            throw new InvalidDataException("session 头不能按帧头解析。");

        var size = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
        if (size > MaxPacketBytes)
            throw new InvalidDataException($"视频帧长度异常：{size} 字节（上限 {MaxPacketBytes}）。");

        var pts = (long)(ptsFlags & PtsMask);
        var isConfig = (ptsFlags & ConfigFlag) != 0;
        var isKey = (ptsFlags & KeyFrameFlag) != 0;
        return (pts, isConfig, isKey, (int)size);
    }

    /// <summary>
    /// 读取握手：可选 1 字节 dummy（forward 模式）、64 字节设备名、4 字节 codec id、12 字节 session 头。
    /// </summary>
    public static async Task<ScrcpyHandshake> ReadHandshakeAsync(
        Stream source, bool forwardDummyByte = true, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (forwardDummyByte)
        {
            var dummy = new byte[1];
            if (await ReadFullAsync(source, dummy, ct).ConfigureAwait(false) < 1)
                throw new InvalidDataException("未收到 scrcpy dummy 字节（server 可能未就绪）。");
        }

        var nameBuf = new byte[DeviceNameSize];
        if (await ReadFullAsync(source, nameBuf, ct).ConfigureAwait(false) < DeviceNameSize)
            throw new InvalidDataException("设备名读取不完整。");
        var name = Encoding.UTF8.GetString(nameBuf).TrimEnd('\0');

        var codecBuf = new byte[4];
        if (await ReadFullAsync(source, codecBuf, ct).ConfigureAwait(false) < 4)
            throw new InvalidDataException("codec id 读取不完整。");
        var codec = Encoding.ASCII.GetString(codecBuf);

        var session = new byte[PacketHeaderSize];
        if (await ReadFullAsync(source, session, ct).ConfigureAwait(false) < PacketHeaderSize)
            throw new InvalidDataException("session 头读取不完整。");
        if (!IsSessionHeader(session))
            throw new InvalidDataException("握手缺少 scrcpy session 头。");
        var (width, height) = ParseSessionHeader(session);

        return new ScrcpyHandshake(name, codec, width, height);
    }

    /// <summary>持续读取视频帧/会话头，直到干净结束或取消。</summary>
    public static async IAsyncEnumerable<ScrcpyVideoPacket> ReadPacketsAsync(
        Stream source,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var header = new byte[PacketHeaderSize];

        while (true)
        {
            var h = await ReadFullAsync(source, header, ct).ConfigureAwait(false);
            if (h == 0)
                yield break;
            if (h < PacketHeaderSize)
                throw new InvalidDataException($"视频帧头被截断：{h}/{PacketHeaderSize} 字节。");

            if (IsSessionHeader(header))
            {
                var (width, height) = ParseSessionHeader(header);
                yield return new ScrcpyVideoPacket(0, false, false, 0, Array.Empty<byte>(), true, width, height);
                continue;
            }

            var (pts, isConfig, isKey, size) = ParseHeader(header);
            var payload = new byte[size];
            var p = await ReadFullAsync(source, payload, ct).ConfigureAwait(false);
            if (p < size)
                throw new InvalidDataException($"视频帧负载被截断：{p}/{size} 字节。");

            yield return new ScrcpyVideoPacket(pts, isConfig, isKey, size, payload);
        }
    }

    private static async Task<int> ReadFullAsync(Stream source, Memory<byte> buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var r = await source.ReadAsync(buffer[total..], ct).ConfigureAwait(false);
            if (r == 0)
                break;
            total += r;
        }
        return total;
    }
}

/// <summary>Annex-B（起始码 00 00 01 / 00 00 00 01）与 AVCC（4 字节长度前缀）互转工具。</summary>
public static class AnnexB
{
    public static IReadOnlyList<byte[]> SplitNalUnits(byte[] data)
    {
        var nals = new List<byte[]>();
        if (data is null || data.Length == 0)
            return nals;

        var sc = FindStartCode(data, 0, out var codeLen);
        if (sc < 0)
            return nals;

        var nalStart = sc + codeLen;
        while (true)
        {
            var next = FindStartCode(data, nalStart, out var nextLen);
            var nalEnd = next < 0 ? data.Length : next;
            if (nalEnd > nalStart)
                nals.Add(data[nalStart..nalEnd]);
            if (next < 0)
                break;
            nalStart = next + nextLen;
        }
        return nals;
    }

    public static byte[] ToAvccSample(IReadOnlyList<byte[]> nalUnits)
    {
        ArgumentNullException.ThrowIfNull(nalUnits);
        var total = 0;
        foreach (var n in nalUnits)
            total += 4 + n.Length;

        var output = new byte[total];
        var offset = 0;
        foreach (var n in nalUnits)
        {
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset), (uint)n.Length);
            offset += 4;
            n.CopyTo(output, offset);
            offset += n.Length;
        }
        return output;
    }

    private static int FindStartCode(byte[] data, int from, out int codeLen)
    {
        for (var i = from; i + 3 <= data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (i > 0 && data[i - 1] == 0)
                {
                    codeLen = 4;
                    return i - 1;
                }
                codeLen = 3;
                return i;
            }
        }
        codeLen = 0;
        return -1;
    }
}