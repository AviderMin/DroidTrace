using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace DroidTrace.Core.Scrcpy;

/// <summary>scrcpy 视频流中的一帧（payload 为 H.264/H.265 Annex-B 码流）。</summary>
public sealed record ScrcpyVideoPacket(
    long PtsMicros,
    bool IsConfig,
    bool IsKeyFrame,
    int Size,
    byte[] Payload);

/// <summary>
/// scrcpy 5.x 视频 socket 协议解析：连接建立后先收 64 字节设备名，
/// 随后为连续的报文：12 字节帧头（8 字节 PTS+标志，大端；4 字节负载长度，大端）+ 负载。
/// PTS 高位携带标志：bit63=codec config，bit62=key frame。
/// </summary>
public static class ScrcpyVideoProtocol
{
    public const int DeviceNameSize = 64;
    public const int PacketHeaderSize = 12;
    public const int MaxPacketBytes = 16 * 1024 * 1024;

    private const ulong ConfigFlag = 1UL << 63;
    private const ulong KeyFrameFlag = 1UL << 62;
    private const ulong PtsMask = 0x3FFFFFFFFFFFFFFFUL;

    /// <summary>解析 12 字节帧头。长度越界抛 <see cref="InvalidDataException"/>。</summary>
    public static (long PtsMicros, bool IsConfig, bool IsKeyFrame, int Size) ParseHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < PacketHeaderSize)
            throw new ArgumentException("帧头不足 12 字节。", nameof(header));

        var ptsFlags = BinaryPrimitives.ReadUInt64BigEndian(header[..8]);
        var size = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
        if (size > MaxPacketBytes)
            throw new InvalidDataException($"视频帧长度异常：{size} 字节（上限 {MaxPacketBytes}）。");

        var pts = (long)(ptsFlags & PtsMask);
        var isConfig = (ptsFlags & ConfigFlag) != 0;
        var isKey = (ptsFlags & KeyFrameFlag) != 0;
        return (pts, isConfig, isKey, (int)size);
    }

    /// <summary>读取连接开头的 64 字节设备名（去除尾部 \0）。</summary>
    public static async Task<string> ReadDeviceNameAsync(Stream source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var buf = new byte[DeviceNameSize];
        var read = await ReadFullAsync(source, buf, ct).ConfigureAwait(false);
        if (read < DeviceNameSize)
            throw new InvalidDataException($"设备名读取不完整：{read}/{DeviceNameSize} 字节。");
        return Encoding.UTF8.GetString(buf).TrimEnd('\0');
    }

    /// <summary>持续读取视频帧，直到对流干净结束（返回 0 字节）或取消。</summary>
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
                yield break; // 干净结束
            if (h < PacketHeaderSize)
                throw new InvalidDataException($"视频帧头被截断：{h}/{PacketHeaderSize} 字节。");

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
    /// <summary>按起始码切分为 NAL 单元（返回不含起始码的负载）。</summary>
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

    /// <summary>把一组 NAL 单元拼成 AVCC 样本（每单元前加 4 字节大端长度）。</summary>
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
                if (i > from && data[i - 1] == 0)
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
