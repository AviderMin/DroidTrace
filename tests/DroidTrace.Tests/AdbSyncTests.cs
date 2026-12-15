using System.Buffers.Binary;
using System.Text;
using DroidTrace.Core.Adb;

namespace DroidTrace.Tests;

/// <summary>单向回环流：Read 从预置响应读取，Write 捕获到内部缓冲，用于 sync 帧测试。</summary>
internal sealed class FakeDuplexStream : Stream
{
    private readonly MemoryStream _in;
    private readonly MemoryStream _out = new();

    public FakeDuplexStream(byte[] response) => _in = new MemoryStream(response);

    public byte[] Written => _out.ToArray();

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
    public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}

[TestClass]
public sealed class AdbSyncTests
{
    private static byte[] Frame(string id, byte[] payload)
    {
        var result = new byte[8 + payload.Length];
        Encoding.ASCII.GetBytes(id, 0, 4, result, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)payload.Length);
        payload.CopyTo(result, 8);
        return result;
    }

    // DENT 布局：id(4) + mode(4) + size(4) + time(4) + namelen(4) + name(namelen)
    private static byte[] Dent(string name, uint mode, uint size, uint time)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var frame = new byte[20 + nameBytes.Length];
        Encoding.ASCII.GetBytes("DENT", 0, 4, frame, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), mode);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), size);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(12), time);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(16), (uint)nameBytes.Length);
        nameBytes.CopyTo(frame, 20);
        return frame;
    }

    // LIST 的终止帧 DONE 是完整 20 字节 DENT 头（name 为空）。
    private static byte[] DoneDent()
    {
        var frame = new byte[20];
        Encoding.ASCII.GetBytes("DONE", 0, 4, frame, 0);
        return frame;
    }

    // FAIL 帧：id(4) + 声明长度(4) + 消息体；声明长度可远大于实际消息体。
    private static byte[] FailHeader(int declaredLength, string message)
    {
        var msg = Encoding.UTF8.GetBytes(message);
        var frame = new byte[8 + msg.Length];
        Encoding.ASCII.GetBytes("FAIL", 0, 4, frame, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), (uint)declaredLength);
        msg.CopyTo(frame, 8);
        return frame;
    }

    [TestMethod]
    public async Task SendAsync_EmitsSendDataDoneFrames()
    {
        var fake = new FakeDuplexStream(Encoding.ASCII.GetBytes("OKAY"));
        var sync = new AdbSyncClient(fake);
        var content = new MemoryStream(Encoding.UTF8.GetBytes("hello"));

        await sync.SendAsync("/data/local/tmp/scrcpy-server", content, AdbSyncClient.Mode0755);

        var text = Encoding.ASCII.GetString(fake.Written);
        Assert.AreEqual("SEND", Encoding.ASCII.GetString(fake.Written, 0, 4));
        StringAssert.Contains(text, "/data/local/tmp/scrcpy-server,33261"); // 0100755 = 33261
        StringAssert.Contains(text, "DATA");
        StringAssert.Contains(text, "hello");
        StringAssert.Contains(text, "DONE");
    }

    [TestMethod]
    public async Task RecvAsync_ReadsDataUntilDone()
    {
        var payloadBytes = Encoding.UTF8.GetBytes("world");
        var response = new List<byte>();
        response.AddRange(Frame("DATA", payloadBytes));
        response.AddRange(Frame("DONE", Array.Empty<byte>()));
        var fake = new FakeDuplexStream(response.ToArray());
        var sync = new AdbSyncClient(fake);
        var output = new MemoryStream();

        var bytes = await sync.RecvAsync("/sdcard/x.txt", output);

        Assert.AreEqual(5L, bytes);
        Assert.AreEqual("world", Encoding.UTF8.GetString(output.ToArray()));
        Assert.AreEqual("RECV", Encoding.ASCII.GetString(fake.Written, 0, 4));
    }

    [TestMethod]
    public async Task ListAsync_ParsesDentEntries()
    {
        var response = new List<byte>();
        response.AddRange(Dent("foo", AdbSyncClient.Mode0644, 10, 0));
        response.AddRange(DoneDent());
        var fake = new FakeDuplexStream(response.ToArray());
        var sync = new AdbSyncClient(fake);

        var entries = await sync.ListAsync("/sdcard/");

        Assert.HasCount(1, entries);
        Assert.AreEqual("foo", entries[0].Name);
        Assert.AreEqual(10L, entries[0].Size);
        Assert.AreEqual(AdbSyncClient.Mode0644, entries[0].Mode);
    }

    [TestMethod]
    public async Task RecvAsync_FailFrame_ThrowsWithoutAllocatingDeclaredLength()
    {
        var fake = new FakeDuplexStream(FailHeader(int.MaxValue, "failure"));
        var sync = new AdbSyncClient(fake);

        var ex = await Assert.ThrowsAsync<AdbException>(
            () => sync.RecvAsync("/sdcard/x.txt", new MemoryStream()));

        StringAssert.Contains(ex.Message, "FAIL");
        StringAssert.Contains(ex.Message, "失败");
        StringAssert.Contains(ex.Message, "failure");
    }

    [TestMethod]
    public async Task ListAsync_FailFrame_ThrowsWithoutAllocatingDeclaredLength()
    {
        var fake = new FakeDuplexStream(FailHeader(int.MaxValue, "failure"));
        var sync = new AdbSyncClient(fake);

        var ex = await Assert.ThrowsAsync<AdbException>(
            () => sync.ListAsync("/sdcard/"));

        StringAssert.Contains(ex.Message, "FAIL");
        StringAssert.Contains(ex.Message, "失败");
        StringAssert.Contains(ex.Message, "failure");
    }
}
