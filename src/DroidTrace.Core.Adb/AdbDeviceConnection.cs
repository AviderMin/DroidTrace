using System.Net.Sockets;
using System.Text;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 已绑定到某个 transport_id 的 ADB 连接。一个连接只能承载一条服务请求，
/// 用完即弃（exec-out 流关闭时自动断开底层套接字）。
/// </summary>
public sealed class AdbDeviceConnection : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;

    internal AdbDeviceConnection(TcpClient client, NetworkStream stream, int transportId)
    {
        _client = client;
        _stream = stream;
        TransportId = transportId;
    }

    public int TransportId { get; }

    /// <summary>执行 exec-out：返回原始字节流（关闭即断连），用于二进制/日志采集。</summary>
    public async Task<Stream> ExecOutAsync(string command, CancellationToken ct = default)
    {
        await AdbIo.SendRequestAsync(_stream, $"exec-out:{command}", ct).ConfigureAwait(false);
        await AdbIo.ReadStatusAsync(_stream, ct).ConfigureAwait(false);
        return new AdbOwnedStream(_stream, _client);
    }

    /// <summary>执行 shell 并把全部输出读成字符串。</summary>
    public async Task<string> ShellAsync(string command, CancellationToken ct = default)
    {
        await AdbIo.SendRequestAsync(_stream, $"shell:{command}", ct).ConfigureAwait(false);
        await AdbIo.ReadStatusAsync(_stream, ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        await _stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        try { await _stream.DisposeAsync().ConfigureAwait(false); } catch { }
        _client.Dispose();
    }
}
