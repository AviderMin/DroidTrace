using System.Buffers.Binary;
using System.Text;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

[TestClass]
public sealed class ScrcpyVideoStreamTests
{
    private static byte[] Header(long pts, bool config, bool key, int size)
    {
        ulong v = (ulong)pts;
        if (config) v |= 1UL << 63;
        if (key) v |= 1UL << 62;
        var buf = new byte[ScrcpyVideoProtocol.PacketHeaderSize];
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(0), v);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(8), (uint)size);
        return buf;
    }

    [TestMethod]
    public void ParseHeader_ReadsPtsFlagsAndSize()
    {
        var (pts, config, key, size) = ScrcpyVideoProtocol.ParseHeader(Header(123456, config: true, key: false, size: 5));
        Assert.AreEqual(123456L, pts);
        Assert.IsTrue(config);
        Assert.IsFalse(key);
        Assert.AreEqual(5, size);

        var k = ScrcpyVideoProtocol.ParseHeader(Header(99, config: false, key: true, size: 8));
        Assert.IsFalse(k.IsConfig);
        Assert.IsTrue(k.IsKeyFrame);
        Assert.AreEqual(99L, k.PtsMicros);
    }

    [TestMethod]
    public void ParseHeader_RejectsOversizeLength()
    {
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ScrcpyVideoProtocol.ParseHeader(Header(0, false, false, ScrcpyVideoProtocol.MaxPacketBytes + 1)));
    }

    [TestMethod]
    public async Task ReadDeviceName_TrimsPadding()
    {
        var name = "Pixel-7 Pro";
        var buf = new byte[ScrcpyVideoProtocol.DeviceNameSize];
        Encoding.UTF8.GetBytes(name).CopyTo(buf, 0);
        using var ms = new MemoryStream(buf);

        var read = await ScrcpyVideoProtocol.ReadDeviceNameAsync(ms);
        Assert.AreEqual(name, read);
    }

    [TestMethod]
    public async Task ReadPackets_ParsesConfigAndKeyFrame()
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[ScrcpyVideoProtocol.DeviceNameSize]); // 空设备名占位
        ms.Write(Header(100, config: true, key: false, size: 4));
        ms.Write(new byte[] { 0x67, 0x42, 0x00, 0x1f });
        ms.Write(Header(200, config: false, key: true, size: 3));
        ms.Write(new byte[] { 0x65, 0x01, 0x02 });
        ms.Position = 0;

        // 跳过设备名
        await ScrcpyVideoProtocol.ReadDeviceNameAsync(ms);

        var packets = new List<ScrcpyVideoPacket>();
        await foreach (var p in ScrcpyVideoProtocol.ReadPacketsAsync(ms))
            packets.Add(p);

        Assert.HasCount(2, packets);
        Assert.IsTrue(packets[0].IsConfig);
        Assert.AreEqual(100L, packets[0].PtsMicros);
        CollectionAssert.AreEqual(new byte[] { 0x67, 0x42, 0x00, 0x1f }, packets[0].Payload);

        Assert.IsTrue(packets[1].IsKeyFrame);
        Assert.AreEqual(200L, packets[1].PtsMicros);
        CollectionAssert.AreEqual(new byte[] { 0x65, 0x01, 0x02 }, packets[1].Payload);
    }

    [TestMethod]
    public void AnnexB_SplitAndConvertToAvcc()
    {
        var data = new byte[]
        {
            0, 0, 0, 1, 0x67, 0x42, 0x00, 0x1f, // 4 字节起始码 + NAL1
            0, 0, 1, 0x68, 0xce,                // 3 字节起始码 + NAL2
        };

        var nals = AnnexB.SplitNalUnits(data);
        Assert.HasCount(2, nals);
        CollectionAssert.AreEqual(new byte[] { 0x67, 0x42, 0x00, 0x1f }, nals[0]);
        CollectionAssert.AreEqual(new byte[] { 0x68, 0xce }, nals[1]);

        var avcc = AnnexB.ToAvccSample(nals);
        // 第一个 NAL: 4 字节长度(=4) + 数据；第二个: 长度(=2)+数据
        Assert.AreEqual(4 + 4 + 4 + 2, avcc.Length);
        Assert.AreEqual(4u, BinaryPrimitives.ReadUInt32BigEndian(avcc.AsSpan(0)));
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32BigEndian(avcc.AsSpan(8)));
    }

    [TestMethod]
    public void AnnexB_SplitHandlesLeadingZeroPaddingAndConsecutiveStartCodes()
    {
        var data = new byte[]
        {
            0, 0, 0, 0, 1, 0x67, 0x42, // 前导 zero_byte + 4 字节起始码 + NAL1
            0, 0, 1,                   // 空段后紧跟下一帧起始码
            0, 0, 0, 1, 0x68, 0xCE,    // 4 字节起始码 + NAL2
        };

        var nals = AnnexB.SplitNalUnits(data);
        Assert.HasCount(2, nals);
        CollectionAssert.AreEqual(new byte[] { 0x67, 0x42 }, nals[0]);
        CollectionAssert.AreEqual(new byte[] { 0x68, 0xCE }, nals[1]);
    }
}
