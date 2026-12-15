using System.Buffers.Binary;
using System.Text;

namespace DroidTrace.Core.Scrcpy;

/// <summary>一个待封装的编码帧（Annex-B 码流）。</summary>
public sealed record VideoFrame(long PtsMicros, bool IsKeyFrame, byte[] AnnexBPayload);

/// <summary>MP4 封装编码类型。</summary>
public enum Mp4Codec
{
    H264,
    H265,
}

/// <summary>
/// 纯 C# 的 Annex-B → MP4 封装（H.264: avc1/avcC；H.265: hvc1/hvcC）。
/// 逐帧把 Annex-B 转为 AVCC 样本写入 mdat，并生成最小可用 moov
/// （mvhd/trak/tkhd/mdia/mdhd/hdlr/minf/vmhd/dinf/stbl/stsd/stts/stss/stsc/stsz/stco）。
/// width/height 为容器展示值，可传 0（解码尺寸以 SPS 为准）。
/// </summary>
public static class Mp4Muxer
{
    public static void Write(
        Stream output,
        Mp4Codec codec,
        byte[] codecConfigAnnexB,
        IReadOnlyList<VideoFrame> frames,
        int timescale = 1_000_000,
        ushort width = 0,
        ushort height = 0)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(codecConfigAnnexB);
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
            throw new ArgumentException("没有可封装的帧。", nameof(frames));
        if (timescale <= 0)
            throw new ArgumentOutOfRangeException(nameof(timescale));

        var sampleEntry = BuildSampleEntry(codec, codecConfigAnnexB, width, height);

        var samples = new byte[frames.Count][];
        var sizes = new int[frames.Count];
        var mdatPayload = 0;
        for (var i = 0; i < frames.Count; i++)
        {
            var avcc = AnnexB.ToAvccSample(AnnexB.SplitNalUnits(frames[i].AnnexBPayload));
            samples[i] = avcc;
            sizes[i] = avcc.Length;
            mdatPayload += avcc.Length;
        }

        var pts = new long[frames.Count];
        for (var i = 0; i < frames.Count; i++)
            pts[i] = frames[i].PtsMicros;
        var (deltas, totalDuration) = BuildTiming(pts, timescale);

        var keyFlags = new bool[frames.Count];
        for (var i = 0; i < frames.Count; i++)
            keyFlags[i] = frames[i].IsKeyFrame;

        var ftyp = BuildFtyp();
        var firstSampleOffset = (uint)(ftyp.Length + 8);
        var moov = BuildMoov(sampleEntry, sizes, deltas, keyFlags, totalDuration, timescale, width, height, firstSampleOffset);

        output.Write(ftyp, 0, ftyp.Length);
        WriteU32(output, (uint)(8 + mdatPayload));
        WriteFourCc(output, "mdat");
        foreach (var s in samples)
            output.Write(s, 0, s.Length);
        output.Write(moov, 0, moov.Length);
    }

    // ---- 编解码配置 ----

    private static (byte[] Sps, byte[] Pps) ExtractAvcConfig(byte[] config)
    {
        byte[]? sps = null, pps = null;
        foreach (var nal in AnnexB.SplitNalUnits(config))
        {
            if (nal.Length == 0) continue;
            var type = nal[0] & 0x1F;
            if (type == 7) sps = nal;
            else if (type == 8) pps = nal;
        }
        if (sps is null || sps.Length < 4 || pps is null)
            throw new InvalidDataException("H.264 codec config 缺少有效的 SPS/PPS。");
        return (sps, pps);
    }

    private static (byte[] Vps, byte[] Sps, byte[] Pps) ExtractHevcConfig(byte[] config)
    {
        byte[]? vps = null, sps = null, pps = null;
        foreach (var nal in AnnexB.SplitNalUnits(config))
        {
            if (nal.Length < 2) continue;
            var type = (nal[0] >> 1) & 0x3F;
            if (type == 32) vps = nal;
            else if (type == 33) sps = nal;
            else if (type == 34) pps = nal;
        }
        if (vps is null || sps is null || sps.Length < 15 || pps is null)
            throw new InvalidDataException("H.265 codec config 缺少有效的 VPS/SPS/PPS。");
        return (vps, sps, pps);
    }

    private static byte[] BuildAvcC(byte[] configAnnexB)
    {
        var (sps, pps) = ExtractAvcConfig(configAnnexB);
        using var p = new MemoryStream();
        p.WriteByte(1);
        p.WriteByte(sps[1]);
        p.WriteByte(sps[2]);
        p.WriteByte(sps[3]);
        p.WriteByte(0xFF); // lengthSizeMinusOne = 3
        p.WriteByte(0xE1); // numSPS = 1
        WriteU16(p, (ushort)sps.Length);
        p.Write(sps, 0, sps.Length);
        p.WriteByte(1);    // numPPS = 1
        WriteU16(p, (ushort)pps.Length);
        p.Write(pps, 0, pps.Length);
        return Box("avcC", p.ToArray());
    }

    private static byte[] BuildHvcC(byte[] configAnnexB)
    {
        var (vps, sps, pps) = ExtractHevcConfig(configAnnexB);
        using var p = new MemoryStream();
        p.WriteByte(1); // configurationVersion
        int profileSpace = (sps[3] >> 6) & 0x03;
        int tier = (sps[3] >> 5) & 0x01;
        int profileIdc = sps[3] & 0x1F;
        p.WriteByte((byte)((profileSpace << 6) | (tier << 5) | profileIdc));
        p.Write(sps, 4, 4);  // general_profile_compatibility_flags
        p.Write(sps, 8, 6);  // general_constraint_indicator_flags
        p.WriteByte(sps[14]); // general_level_idc
        p.WriteByte(0xF0); p.WriteByte(0x00); // min_spatial_segmentation_idc = 0
        p.WriteByte(0xFC);                    // parallelismType = 0
        p.WriteByte(0xFD);                    // chromaFormat = 1 (4:2:0)
        p.WriteByte(0xF8);                    // bitDepthLumaMinus8 = 0
        p.WriteByte(0xF8);                    // bitDepthChromaMinus8 = 0
        p.WriteByte(0); p.WriteByte(0);       // avgFrameRate = 0
        // constantFrameRate=0 | numTemporalLayers=1 | temporalIdNested=1 | lengthSizeMinusOne=3
        p.WriteByte((byte)((0 << 6) | (1 << 3) | (1 << 2) | 3));

        var arrays = new (int Type, byte[] Nal)[] { (32, vps), (33, sps), (34, pps) };
        p.WriteByte((byte)arrays.Length); // numOfArrays
        foreach (var (type, nal) in arrays)
        {
            p.WriteByte((byte)(0x80 | (type & 0x3F))); // array_completeness=1, reserved=0, NAL_unit_type
            WriteU16(p, 1);                            // numNalus
            WriteU16(p, (ushort)nal.Length);
            p.Write(nal, 0, nal.Length);
        }
        return Box("hvcC", p.ToArray());
    }

    // ---- moov ----

    internal static byte[] BuildSampleEntry(Mp4Codec codec, byte[] codecConfigAnnexB, ushort width, ushort height)
        => codec == Mp4Codec.H264
            ? BuildAvc1(BuildAvcC(codecConfigAnnexB), width, height)
            : BuildHvc1(BuildHvcC(codecConfigAnnexB), width, height);

    internal static (int[] Deltas, int Total) BuildTiming(IReadOnlyList<long> ptsMicros, int timescale)
    {
        var n = ptsMicros.Count;
        var deltas = new int[n];
        long total = 0;
        for (var i = 0; i < n; i++)
        {
            int d = i < n - 1
                ? (int)Math.Max(1, ptsMicros[i + 1] - ptsMicros[i])
                : (i > 0 ? deltas[i - 1] : Math.Max(1, timescale / 30));
            d = Math.Max(1, d);
            deltas[i] = d;
            total += d;
        }
        return (deltas, (int)Math.Min(total, int.MaxValue));
    }

    internal static byte[] BuildMoov(
        byte[] sampleEntry, int[] sizes, int[] deltas, bool[] keyFlags,
        int totalDuration, int timescale, ushort width, ushort height, uint firstSampleOffset)
    {
        var n = sizes.Length;

        var offsets = new uint[n];
        var acc = firstSampleOffset;
        for (var i = 0; i < n; i++)
        {
            offsets[i] = acc;
            acc += (uint)sizes[i];
        }

        var stsd = Full("stsd", 0, 0, U32(1), sampleEntry);

        using var sttsBuf = new MemoryStream();
        WriteU32(sttsBuf, (uint)n);
        for (var i = 0; i < n; i++)
        {
            WriteU32(sttsBuf, 1);
            WriteU32(sttsBuf, (uint)deltas[i]);
        }
        var stts = Full("stts", 0, 0, sttsBuf.ToArray());

        byte[]? stss = null;
        var keys = new List<uint>();
        for (var i = 0; i < n; i++)
            if (keyFlags[i])
                keys.Add((uint)(i + 1));
        if (keys.Count > 0 && keys.Count < n)
        {
            using var ss = new MemoryStream();
            WriteU32(ss, (uint)keys.Count);
            foreach (var k in keys) WriteU32(ss, k);
            stss = Full("stss", 0, 0, ss.ToArray());
        }

        var stsc = Full("stsc", 0, 0, U32(1), U32(1), U32(1), U32(1));

        byte[] stsz;
        using (var sz = new MemoryStream())
        {
            WriteU32(sz, 0);
            WriteU32(sz, (uint)n);
            foreach (var s in sizes) WriteU32(sz, (uint)s);
            stsz = Full("stsz", 0, 0, sz.ToArray());
        }

        byte[] stco;
        using (var co = new MemoryStream())
        {
            WriteU32(co, (uint)n);
            foreach (var o in offsets) WriteU32(co, o);
            stco = Full("stco", 0, 0, co.ToArray());
        }

        var stbl = stss is null
            ? Box("stbl", stsd, stts, stsc, stsz, stco)
            : Box("stbl", stsd, stts, stss, stsc, stsz, stco);

        var minf = Box("minf", BuildVmhd(), BuildDinf(), stbl);
        var mdia = Box("mdia", BuildMdhd(timescale, totalDuration), BuildHdlr(), minf);
        var trak = Box("trak", BuildTkhd(totalDuration, width, height), mdia);
        return Box("moov", BuildMvhd(timescale, totalDuration), trak);
    }

    // ---- 各 box ----

    internal static byte[] BuildFtyp()
        => Box("ftyp",
            Ascii("isom"), U32(0x200),
            Ascii("isom"), Ascii("iso2"), Ascii("avc1"), Ascii("mp41"));

    private static byte[] BuildMvhd(int timescale, int duration)
    {
        using var p = new MemoryStream();
        WriteU32(p, 0); WriteU32(p, 0);
        WriteU32(p, (uint)timescale);
        WriteU32(p, (uint)duration);
        WriteU32(p, 0x00010000);
        WriteU16(p, 0x0100);
        WriteU16(p, 0);
        WriteU32(p, 0); WriteU32(p, 0);
        WriteMatrix(p);
        p.Write(new byte[24], 0, 24);
        WriteU32(p, 2);
        return Full("mvhd", 0, 0, p.ToArray());
    }

    private static byte[] BuildTkhd(int duration, ushort width, ushort height)
    {
        using var p = new MemoryStream();
        WriteU32(p, 0); WriteU32(p, 0);
        WriteU32(p, 1);
        WriteU32(p, 0);
        WriteU32(p, (uint)duration);
        WriteU32(p, 0); WriteU32(p, 0);
        WriteU16(p, 0); WriteU16(p, 0); WriteU16(p, 0); WriteU16(p, 0);
        WriteMatrix(p);
        WriteU32(p, (uint)width << 16);
        WriteU32(p, (uint)height << 16);
        return Full("tkhd", 0, 0x000007, p.ToArray());
    }

    private static byte[] BuildMdhd(int timescale, int duration)
    {
        using var p = new MemoryStream();
        WriteU32(p, 0); WriteU32(p, 0);
        WriteU32(p, (uint)timescale);
        WriteU32(p, (uint)duration);
        WriteU16(p, 0x55C4);
        WriteU16(p, 0);
        return Full("mdhd", 0, 0, p.ToArray());
    }

    private static byte[] BuildHdlr()
    {
        using var p = new MemoryStream();
        WriteU32(p, 0);
        WriteFourCc(p, "vide");
        WriteU32(p, 0); WriteU32(p, 0); WriteU32(p, 0);
        var name = Encoding.ASCII.GetBytes("VideoHandler\0");
        p.Write(name, 0, name.Length);
        return Full("hdlr", 0, 0, p.ToArray());
    }

    private static byte[] BuildVmhd()
    {
        using var p = new MemoryStream();
        WriteU16(p, 0); WriteU16(p, 0); WriteU16(p, 0); WriteU16(p, 0);
        return Full("vmhd", 0, 1, p.ToArray());
    }

    private static byte[] BuildDinf()
    {
        var dref = Full("dref", 0, 0, U32(1), Full("url ", 0, 1));
        return Box("dinf", dref);
    }

    private static byte[] BuildAvc1(byte[] avcC, ushort width, ushort height)
        => BuildVisualSampleEntry("avc1", avcC, width, height);

    private static byte[] BuildHvc1(byte[] hvcC, ushort width, ushort height)
        => BuildVisualSampleEntry("hvc1", hvcC, width, height);

    private static byte[] BuildVisualSampleEntry(string type, byte[] configBox, ushort width, ushort height)
    {
        using var p = new MemoryStream();
        p.Write(new byte[6], 0, 6);
        WriteU16(p, 1);
        WriteU16(p, 0); WriteU16(p, 0);
        p.Write(new byte[12], 0, 12);
        WriteU16(p, width);
        WriteU16(p, height);
        WriteU32(p, 0x00480000);
        WriteU32(p, 0x00480000);
        WriteU32(p, 0);
        WriteU16(p, 1);
        p.Write(new byte[32], 0, 32);
        WriteU16(p, 0x0018);
        WriteU16(p, 0xFFFF);
        p.Write(configBox, 0, configBox.Length);
        return Box(type, p.ToArray());
    }

    private static void WriteMatrix(Stream s)
    {
        WriteU32(s, 0x00010000); WriteU32(s, 0); WriteU32(s, 0);
        WriteU32(s, 0); WriteU32(s, 0x00010000); WriteU32(s, 0);
        WriteU32(s, 0); WriteU32(s, 0); WriteU32(s, 0x40000000);
    }

    // ---- 基础 box 工具 ----

    private static byte[] Box(string type, params byte[][] parts) => Build(type, null, parts);

    private static byte[] Full(string type, byte version, uint flags, params byte[][] parts)
        => Build(type, (version, flags), parts);

    private static byte[] Build(string type, (byte Version, uint Flags)? vf, byte[][] parts)
    {
        var extra = vf.HasValue ? 4 : 0;
        var size = 8 + extra + parts.Sum(p => p.Length);
        var buf = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0), (uint)size);
        Encoding.ASCII.GetBytes(type, 0, 4, buf, 4);
        var o = 8;
        if (vf is { } v)
        {
            buf[o++] = v.Version;
            buf[o++] = (byte)(v.Flags >> 16);
            buf[o++] = (byte)(v.Flags >> 8);
            buf[o++] = (byte)v.Flags;
        }
        foreach (var p in parts)
        {
            p.CopyTo(buf, o);
            o += p.Length;
        }
        return buf;
    }

    private static byte[] U32(uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        return b;
    }

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    private static void WriteU16(Stream s, ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, v);
        s.Write(b);
    }

    private static void WriteU32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        s.Write(b);
    }

    private static void WriteFourCc(Stream s, string fourcc) => s.Write(Encoding.ASCII.GetBytes(fourcc));
}

/// <summary>兼容入口：H.264 → MP4（委托给 <see cref="Mp4Muxer"/>）。</summary>
public static class H264Mp4Muxer
{
    public static void Write(
        Stream output,
        byte[] codecConfigAnnexB,
        IReadOnlyList<VideoFrame> frames,
        int timescale = 1_000_000,
        ushort width = 0,
        ushort height = 0)
        => Mp4Muxer.Write(output, Mp4Codec.H264, codecConfigAnnexB, frames, timescale, width, height);
}
