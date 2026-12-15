using System.Buffers.Binary;
using System.Text;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

[TestClass]
public sealed class H264Mp4MuxerTests
{
    private static readonly byte[] Config =
    [
        0, 0, 0, 1, 0x67, 0x42, 0xC0, 0x1E,       // SPS (profile/compat/level 在 1..3)
        0, 0, 0, 1, 0x68, 0xCE, 0x06, 0xE2,       // PPS
    ];

    private static int IndexOfAscii(byte[] data, string ascii)
    {
        var needle = Encoding.ASCII.GetBytes(ascii);
        for (var i = 0; i + needle.Length <= data.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < needle.Length; j++)
                if (data[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    [TestMethod]
    public void Write_ProducesValidTopLevelBoxes()
    {
        var frames = new[]
        {
            new VideoFrame(0, true, new byte[] { 0, 0, 0, 1, 0x65, 0x88, 0x84, 0x00 }),
            new VideoFrame(33333, false, new byte[] { 0, 0, 0, 1, 0x41, 0x9A, 0x00 }),
        };
        using var ms = new MemoryStream();
        H264Mp4Muxer.Write(ms, Config, frames, width: 1280, height: 720);
        var bytes = ms.ToArray();

        var types = new List<string>();
        var off = 0;
        while (off + 8 <= bytes.Length)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(off));
            Assert.IsTrue(size >= 8, "box 尺寸非法");
            types.Add(Encoding.ASCII.GetString(bytes, off + 4, 4));
            off += (int)size;
        }
        Assert.AreEqual(bytes.Length, off, "顶层 box 尺寸应完整覆盖文件");
        CollectionAssert.Contains(types, "ftyp");
        CollectionAssert.Contains(types, "mdat");
        CollectionAssert.Contains(types, "moov");

        Assert.IsTrue(IndexOfAscii(bytes, "avc1") > 0, "应含 avc1 样本入口");
        Assert.IsTrue(IndexOfAscii(bytes, "avcC") > 0, "应含 avcC 配置");

        // stsz: [size][ 'stsz' ][ver/flags][sample_size][sample_count]...
        var i = IndexOfAscii(bytes, "stsz");
        Assert.IsTrue(i > 0);
        var sampleCount = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i + 12));
        Assert.AreEqual(2u, sampleCount);
    }

    [TestMethod]
    public void Write_RejectsMissingSpsPps()
    {
        var frames = new[] { new VideoFrame(0, true, new byte[] { 0, 0, 0, 1, 0x65, 0x01 }) };
        using var ms = new MemoryStream();
        // 仅 PPS，没有 SPS
        var badConfig = new byte[] { 0, 0, 0, 1, 0x68, 0xCE };
        Assert.ThrowsExactly<InvalidDataException>(() => H264Mp4Muxer.Write(ms, badConfig, frames));
    }

    [TestMethod]
    public void Write_EmptyFrames_Throws()
    {
        using var ms = new MemoryStream();
        Assert.ThrowsExactly<ArgumentException>(() => H264Mp4Muxer.Write(ms, Config, Array.Empty<VideoFrame>()));
    }

    [TestMethod]
    public void Mp4Muxer_Hevc_WritesHvc1Sample()
    {
        var hevcConfig = new byte[]
        {
            0, 0, 0, 1, 0x40, 0x01, 0x0C, 0x01,                                   // VPS (type 32)
            0, 0, 0, 1, 0x42, 0x01, 0x01, 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x78, 0x00, // SPS (>=15B)
            0, 0, 0, 1, 0x44, 0x01, 0xC0,                                         // PPS (type 34)
        };
        var frames = new[]
        {
            new VideoFrame(0, true, new byte[] { 0, 0, 0, 1, 0x26, 0x01, 0xAA }),
            new VideoFrame(33333, false, new byte[] { 0, 0, 0, 1, 0x02, 0x01, 0xBB }),
        };

        using var ms = new MemoryStream();
        Mp4Muxer.Write(ms, Mp4Codec.H265, hevcConfig, frames, width: 1920, height: 1080);
        var bytes = ms.ToArray();

        Assert.IsTrue(IndexOfAscii(bytes, "hvc1") > 0, "应含 hvc1 样本入口");
        Assert.IsTrue(IndexOfAscii(bytes, "hvcC") > 0, "应含 hvcC 配置");
        var i = IndexOfAscii(bytes, "stsz");
        Assert.IsTrue(i > 0);
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i + 12)));
    }
}
