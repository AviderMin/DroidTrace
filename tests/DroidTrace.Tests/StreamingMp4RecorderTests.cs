using System.Buffers.Binary;
using System.Text;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

[TestClass]
public sealed class StreamingMp4RecorderTests
{
    private static readonly byte[] Config =
    [
        0, 0, 0, 1, 0x67, 0x42, 0xC0, 0x1E,
        0, 0, 0, 1, 0x68, 0xCE, 0x06, 0xE2,
    ];

    private static readonly VideoFrame Frame1 = new(0, true, new byte[] { 0, 0, 0, 1, 0x65, 0x88, 0x84, 0x00 });
    private static readonly VideoFrame Frame2 = new(33333, false, new byte[] { 0, 0, 0, 1, 0x41, 0x9A, 0x00 });

    private sealed class NonSeekableStream : MemoryStream
    {
        public override bool CanSeek => false;
    }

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

    private static void AssertTopLevelBoxesCoverFile(byte[] bytes)
    {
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
    }

    [TestMethod]
    public async Task Recorder_StreamsFramesAndCompletesMp4()
    {
        using var ms = new MemoryStream();
        await using (var recorder = new StreamingMp4Recorder(ms, Mp4Codec.H264, width: 1280, height: 720))
        {
            recorder.OnCodecConfig(Config);
            recorder.OnFrame(Frame1);
            recorder.OnFrame(Frame2);
            recorder.Complete();
        }

        var bytes = ms.ToArray();
        AssertTopLevelBoxesCoverFile(bytes);
        Assert.IsTrue(IndexOfAscii(bytes, "avc1") > 0);
        Assert.IsTrue(IndexOfAscii(bytes, "avcC") > 0);

        var i = IndexOfAscii(bytes, "stsz");
        Assert.IsTrue(i > 0);
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i + 12)));
    }

    [TestMethod]
    public async Task Recorder_EndToEnd_ThroughVideoPump()
    {
        // 构造一段 scrcpy 5.x 视频流：dummy + 设备名 + codec id + session 头 + config/帧
        using var src = new MemoryStream();
        src.WriteByte(0);
        src.Write(new byte[ScrcpyVideoProtocol.DeviceNameSize]);
        src.Write("h264"u8);
        Span<byte> session = stackalloc byte[ScrcpyVideoProtocol.PacketHeaderSize];
        session[0] = 0x80;
        BinaryPrimitives.WriteUInt32BigEndian(session[4..8], 720);
        BinaryPrimitives.WriteUInt32BigEndian(session[8..], 1280);
        src.Write(session);
        WritePacket(src, 0, config: true, key: false, Config);
        WritePacket(src, 0, config: false, key: true, Frame1.AnnexBPayload);
        WritePacket(src, 33333, config: false, key: false, Frame2.AnnexBPayload);
        src.Position = 0;

        using var outMs = new MemoryStream();
        await using (var recorder = new StreamingMp4Recorder(outMs, Mp4Codec.H264))
        {
            await ScrcpyVideoPump.PumpAsync(src, recorder);
            recorder.Complete();
        }

        var bytes = outMs.ToArray();
        AssertTopLevelBoxesCoverFile(bytes);
        var i = IndexOfAscii(bytes, "stsz");
        Assert.IsTrue(i > 0);
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i + 12)));
    }

    [TestMethod]
    public void Recorder_RejectsNonSeekableStream()
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            new StreamingMp4Recorder(new NonSeekableStream(), Mp4Codec.H264));
    }

    private static void WritePacket(Stream s, long pts, bool config, bool key, byte[] payload)
    {
        ulong v = (ulong)pts;
        if (config) v |= 1UL << 62;
        if (key) v |= 1UL << 61;
        Span<byte> header = stackalloc byte[ScrcpyVideoProtocol.PacketHeaderSize];
        BinaryPrimitives.WriteUInt64BigEndian(header[..8], v);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)payload.Length);
        s.Write(header);
        s.Write(payload, 0, payload.Length);
    }
}
