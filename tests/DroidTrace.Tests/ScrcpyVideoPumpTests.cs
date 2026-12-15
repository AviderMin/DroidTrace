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

        public void OnCodecConfig(byte[] annexBConfig) => Configs.Add(annexBConfig);
        public void OnFrame(VideoFrame frame) => Frames.Add(frame);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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
    public async Task Pump_ForwardsConfigAndFrames()
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[ScrcpyVideoProtocol.DeviceNameSize]);
        ms.Write(Header(0, config: true, key: false, size: 4));
        ms.Write(new byte[] { 0x67, 0x42, 0x00, 0x1f });
        ms.Write(Header(33333, config: false, key: true, size: 3));
        ms.Write(new byte[] { 0x65, 0x01, 0x02 });
        ms.Position = 0;

        var sink = new RecordingSink();
        await ScrcpyVideoPump.PumpAsync(ms, sink);

        Assert.HasCount(1, sink.Configs);
        CollectionAssert.AreEqual(new byte[] { 0x67, 0x42, 0x00, 0x1f }, sink.Configs[0]);
        Assert.HasCount(1, sink.Frames);
        Assert.IsTrue(sink.Frames[0].IsKeyFrame);
        Assert.AreEqual(33333L, sink.Frames[0].PtsMicros);
    }
}
