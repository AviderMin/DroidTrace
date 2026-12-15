using System.Buffers.Binary;
using System.Text;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

[TestClass]
public sealed class ScrcpyVideoStreamTests
{
    private static byte[] FrameHeader(long pts, bool config, bool key, int size)
    {
        ulong v = (ulong)pts;
        if (config) v |= 1UL << 62;
        if (key) v |= 1UL << 61;
        var buf = new byte[ScrcpyVideoProtocol.PacketHeaderSize];
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(0), v);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8), (uint)size);
        return buf;
    }

    private static byte[] SessionHeader(int width, int height)
    {
        var buf = new byte[ScrcpyVideoProtocol.PacketHeaderSize];
        buf[0] = 0x80;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8), (uint)height);
        return buf;
    }

    [TestMethod]
    public void ParseHeader_ReadsPtsFlagsAndSize()
    {
        var (pts, config, key, size) = ScrcpyVideoProtocol.ParseHeader(FrameHeader(123456, config: true, key: false, size: 5));
        Assert.AreEqual(123456L, pts);
        Assert.IsTrue(config);
        Assert.IsFalse(key);
        Assert.AreEqual(5, size);

        var k = ScrcpyVideoProtocol.ParseHeader(FrameHeader(99, config: false, key: true, size: 8));
        Assert.IsFalse(k.IsConfig);
        Assert.IsTrue(k.IsKeyFrame);
        Assert.AreEqual(99L, k.PtsMicros);
    }

    [TestMethod]
    public void ParseHeader_RejectsOversizeAndSession()
    {
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ScrcpyVideoProtocol.ParseHeader(FrameHeader(0, false, false, ScrcpyVideoProtocol.MaxPacketBytes + 1)));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ScrcpyVideoProtocol.ParseHeader(SessionHeader(100, 200)));
    }

    [TestMethod]
    public void SessionHeader_IsDetectedAndParsed()
    {
        var header = SessionHeader(1080, 2400);
        Assert.IsTrue(ScrcpyVideoProtocol.IsSessionHeader(header));
        var (w, h) = ScrcpyVideoProtocol.ParseSessionHeader(header);
        Assert.AreEqual(1080, w);
        Assert.AreEqual(2400, h);
        Assert.IsFalse(ScrcpyVideoProtocol.IsSessionHeader(FrameHeader(1, false, true, 10)));
    }

    [TestMethod]
    public async Task ReadHandshake_ConsumesDummyNameCodecAndSession()
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0); // forward dummy
        var name = new byte[ScrcpyVideoProtocol.DeviceNameSize];
        Encoding.UTF8.GetBytes("Redmi-Test").CopyTo(name, 0);
        ms.Write(name);
        ms.Write(Encoding.ASCII.GetBytes("h264"));
        ms.Write(SessionHeader(720, 1280));
        ms.Position = 0;

        var hs = await ScrcpyVideoProtocol.ReadHandshakeAsync(ms);
        Assert.AreEqual("Redmi-Test", hs.DeviceName);
        Assert.AreEqual("h264", hs.CodecId);
        Assert.AreEqual(720, hs.Width);
        Assert.AreEqual(1280, hs.Height);
    }

    [TestMethod]
    public async Task ReadPackets_ReadsSessionConfigAndKeyFrame()
    {
        using var ms = new MemoryStream();
        ms.Write(SessionHeader(1080, 2400));
        ms.Write(FrameHeader(100, config: true, key: false, size: 4));
        ms.Write(new byte[] { 0x67, 0x42, 0x00, 0x1f });
        ms.Write(FrameHeader(200, config: false, key: true, size: 3));
        ms.Write(new byte[] { 0x65, 0x01, 0x02 });
        ms.Position = 0;

        var packets = new List<ScrcpyVideoPacket>();
        await foreach (var p in ScrcpyVideoProtocol.ReadPacketsAsync(ms))
            packets.Add(p);

        Assert.HasCount(3, packets);
        Assert.IsTrue(packets[0].IsSession);
        Assert.AreEqual(1080, packets[0].Width);
        Assert.AreEqual(2400, packets[0].Height);

        Assert.IsTrue(packets[1].IsConfig);
        CollectionAssert.AreEqual(new byte[] { 0x67, 0x42, 0x00, 0x1f }, packets[1].Payload);

        Assert.IsTrue(packets[2].IsKeyFrame);
        CollectionAssert.AreEqual(new byte[] { 0x65, 0x01, 0x02 }, packets[2].Payload);
    }

    [TestMethod]
    public void AnnexB_SplitAndConvertToAvcc()
    {
        var data = new byte[]
        {
            0, 0, 0, 1, 0x67, 0x42, 0x00, 0x1f,
            0, 0, 1, 0x68, 0xce,
        };

        var nals = AnnexB.SplitNalUnits(data);
        Assert.HasCount(2, nals);
        CollectionAssert.AreEqual(new byte[] { 0x67, 0x42, 0x00, 0x1f }, nals[0]);
        CollectionAssert.AreEqual(new byte[] { 0x68, 0xce }, nals[1]);

        var avcc = AnnexB.ToAvccSample(nals);
        Assert.AreEqual(4 + 4 + 4 + 2, avcc.Length);
        Assert.AreEqual(4u, BinaryPrimitives.ReadUInt32BigEndian(avcc.AsSpan(0)));
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32BigEndian(avcc.AsSpan(8)));
    }
}