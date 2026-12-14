using System.Buffers;
using System.Text;

namespace DroidTrace.Core.Adb;

/// <summary>ADB 套接字帧读写的底层工具。</summary>
internal static class AdbIo
{
    public static async Task SendRequestAsync(Stream stream, string service, CancellationToken ct)
    {
        var frame = Encoding.ASCII.GetBytes(AdbProtocol.EncodeRequest(service));
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>读取 4 字节状态；OKAY 正常返回，FAIL 抛出带服务端消息的异常。</summary>
    public static async Task ReadStatusAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4];
        await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        var status = Encoding.ASCII.GetString(buffer);
        if (status == "FAIL")
        {
            var message = await ReadLengthPrefixedAsync(stream, ct).ConfigureAwait(false);
            throw new AdbException($"ADB 服务端拒绝请求: {Encoding.UTF8.GetString(message)}");
        }
        if (status != "OKAY")
            throw new AdbException($"未知 ADB 状态帧: '{status}'");
    }

    /// <summary>读取 4 字节状态并连同其后的长度前缀消息一起返回（host: 类服务常用）。</summary>
    public static async Task<(bool Ok, string Message)> ReadStatusMessageAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4];
        await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        var status = Encoding.ASCII.GetString(buffer);
        var message = await ReadLengthPrefixedAsync(stream, ct).ConfigureAwait(false);
        var text = Encoding.UTF8.GetString(message);
        if (status == "FAIL")
            return (false, text);
        if (status != "OKAY")
            throw new AdbException($"未知 ADB 状态帧: '{status}'");
        return (true, text);
    }

    /// <summary>读取 4 位十六进制长度 + 对应负载。</summary>
    public static async Task<byte[]> ReadLengthPrefixedAsync(Stream stream, CancellationToken ct)
    {
        var length = await ReadLengthAsync(stream, ct).ConfigureAwait(false);
        if (length <= 0)
            return Array.Empty<byte>();
        var data = new byte[length];
        await stream.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        return data;
    }

    public static async Task<int> ReadLengthAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4];
        await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        var hex = Encoding.ASCII.GetString(buffer);
        if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var length))
            throw new AdbException($"非法的长度帧: '{hex}'");
        return length;
    }
}
