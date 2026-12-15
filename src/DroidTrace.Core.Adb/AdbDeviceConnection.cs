using System.Net.Sockets;
using System.Text;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 已绑定到某个 transport_id 的 ADB 连接。一个连接只能承载一条服务请求，
/// 用完即弃（exec 流关闭时自动断开底层套接字）。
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

    /// <summary>
    /// 执行原始输出命令：设备端服务为 <c>exec:</c>（adb 客户端的 exec-out 即映射到此，
    /// 无 pty、不做 \r\n 转换）。返回原始字节流（关闭即断连）。
    /// </summary>
    public async Task<Stream> ExecOutAsync(string command, CancellationToken ct = default)
    {
        await AdbIo.SendRequestAsync(_stream, $"exec:{command}", ct).ConfigureAwait(false);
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

    /// <summary>发送任意设备服务并读取到 EOF 的文本（如 tcpip:5555）。</summary>
    public async Task<string> ExecServiceTextAsync(string service, CancellationToken ct = default)
    {
        await AdbIo.SendRequestAsync(_stream, service, ct).ConfigureAwait(false);
        await AdbIo.ReadStatusAsync(_stream, ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        await _stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>打开任意设备服务并返回原始字节流（如 <c>localabstract:scrcpy</c>）。</summary>
    public async Task<Stream> OpenServiceAsync(string service, CancellationToken ct = default)
    {
        await AdbIo.SendRequestAsync(_stream, service, ct).ConfigureAwait(false);
        await AdbIo.ReadStatusAsync(_stream, ct).ConfigureAwait(false);
        return new AdbOwnedStream(_stream, _client);
    }

    /// <summary>在当前 transport 上开启 sync 子协议会话，返回 AdbSyncClient（拥有本连接）。</summary>
    public async Task<AdbSyncClient> StartSyncAsync(CancellationToken ct = default)
    {
        await AdbIo.SendRequestAsync(_stream, "sync:", ct).ConfigureAwait(false);
        await AdbIo.ReadStatusAsync(_stream, ct).ConfigureAwait(false);
        return new AdbSyncClient(_stream, this);
    }

    public async ValueTask DisposeAsync()
    {
        try { await _stream.DisposeAsync().ConfigureAwait(false); } catch { }
        _client.Dispose();
    }
}
