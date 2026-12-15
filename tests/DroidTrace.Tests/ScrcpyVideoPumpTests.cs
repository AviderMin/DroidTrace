using System.Buffers.Binary;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

[TestClass]
public sealed class ScrcpyVideoPumpTests
{
    private sealed class RecordingSink : IVideoFrameSink
    {
        public List<byte[]> Configs { get; } = new();
        public List<VideoFrame> Frames { get; } = new();
        public List<(int W, int H)> Sessions { get; } = new();

        public void OnSession(int width, int height) => Sessions.Add((width, height));
        public void OnCodecConfig(byte[] annexBConfig) => Configs.Add(annexBConfig);
        public void OnFrame(VideoFrame frame) => Frames.Add(frame);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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
    public async Task Pump_ConsumesHandshakeAndForwardsConfigFrameSession()
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0); // forward dummy
        ms.Write(new byte[ScrcpyVideoProtocol.DeviceNameSize]);
        ms.Write("h264"u8);
        ms.Write(SessionHeader(720, 1280));
        ms.Write(FrameHeader(100, config: true, key: false, size: 4));
        ms.Write(new byte[] { 0x67, 0x42, 0x00, 0x1f });
        ms.Write(FrameHeader(200, config: false, key: true, size: 3));
        ms.Write(new byte[] { 0x65, 0x01, 0x02 });
        ms.Write(SessionHeader(1080, 2400)); // 旋转/尺寸变化
        ms.Write(FrameHeader(300, config: false, key: false, size: 2));
        ms.Write(new byte[] { 0x41, 0x01 });
        ms.Position = 0;

        var sink = new RecordingSink();
        await ScrcpyVideoPump.PumpAsync(ms, sink);

        Assert.HasCount(1, sink.Configs);
        CollectionAssert.AreEqual(new byte[] { 0x67, 0x42, 0x00, 0x1f }, sink.Configs[0]);
        Assert.HasCount(2, sink.Frames);
        Assert.IsTrue(sink.Frames[0].IsKeyFrame);
        Assert.AreEqual(200L, sink.Frames[0].PtsMicros);
        Assert.HasCount(2, sink.Sessions);
        Assert.AreEqual((720, 1280), sink.Sessions[0]);
        Assert.AreEqual((1080, 2400), sink.Sessions[1]);
    }
}