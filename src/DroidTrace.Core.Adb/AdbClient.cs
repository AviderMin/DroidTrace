using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 直连 127.0.0.1:5037 的原生 ADB 协议客户端。所有方法均使用一次性套接字，
/// 由调用方负责其生命周期（exec-out 返回的流关闭即断连）。
/// </summary>
public sealed class AdbClient
{
    private readonly string _host;
    private readonly int _port;

    public AdbClient(string host = "127.0.0.1", int port = 5037)
    {
        _host = host;
        _port = port;
    }

    public static AdbClient CreateDefault() => new();

    private async Task<TcpClient> ConnectAsync(CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            await client.ConnectAsync(_host, _port, ct).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    /// <summary>确保 adb server 在监听：连不上才启动一次。</summary>
    public async Task EnsureServerAsync(CancellationToken ct = default)
    {
        try
        {
            using var probe = await ConnectAsync(ct).ConfigureAwait(false);
            return;
        }
        catch (SocketException)
        {
            await AdbServer.StartAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>host:devices-l —— 一次性拉取当前设备列表（含 transport_id）。</summary>
    public async Task<AdbDevice[]> GetDevicesAsync(CancellationToken ct = default)
    {
        using var client = await ConnectAsync(ct).ConfigureAwait(false);
        var stream = client.GetStream();
        await AdbIo.SendRequestAsync(stream, "host:devices-l", ct).ConfigureAwait(false);
        await AdbIo.ReadStatusAsync(stream, ct).ConfigureAwait(false);
        var payload = await AdbIo.ReadLengthPrefixedAsync(stream, ct).ConfigureAwait(false);
        return AdbProtocol.ParseDevicesPayload(Encoding.UTF8.GetString(payload));
    }

    /// <summary>host:track-devices-l —— 常驻监听设备上下线/授权状态变化。</summary>
    public async IAsyncEnumerable<AdbDevice[]> TrackDevicesAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var client = await ConnectAsync(ct).ConfigureAwait(false);
        var stream = client.GetStream();
        await AdbIo.SendRequestAsync(stream, "host:track-devices-l", ct).ConfigureAwait(false);
        await AdbIo.ReadStatusAsync(stream, ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            byte[] payload;
            try
            {
                payload = await AdbIo.ReadLengthPrefixedAsync(stream, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
            catch (Exception ex) when (ex is EndOfStreamException or IOException)
            {
                yield break;
            }

            yield return AdbProtocol.ParseDevicesPayload(Encoding.UTF8.GetString(payload));
        }
    }

    /// <summary>打开到指定 transport 的连接，返回可复用一次服务的低层连接。</summary>
    public async Task<AdbDeviceConnection> OpenTransportAsync(int transportId, CancellationToken ct = default)
    {
        var client = await ConnectAsync(ct).ConfigureAwait(false);
        try
        {
            var stream = client.GetStream();
            await AdbIo.SendRequestAsync(stream, $"host:transport:{transportId}", ct).ConfigureAwait(false);
            await AdbIo.ReadStatusAsync(stream, ct).ConfigureAwait(false);
            return new AdbDeviceConnection(client, stream, transportId);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>在指定 transport 上执行 shell 命令并读取全部文本输出。</summary>
    public async Task<string> ShellAsync(int transportId, string command, CancellationToken ct = default)
    {
        await using var conn = await OpenTransportAsync(transportId, ct).ConfigureAwait(false);
        return await conn.ShellAsync(command, ct).ConfigureAwait(false);
    }

    /// <summary>在指定 transport 上执行 exec-out 命令，返回二进制流（避免 \r\n 污染）。</summary>
    public async Task<Stream> ExecOutAsync(int transportId, string command, CancellationToken ct = default)
    {
        // 不释放 conn：返回的流拥有底层套接字，关闭流时一并断连。
        var conn = await OpenTransportAsync(transportId, ct).ConfigureAwait(false);
        return await conn.ExecOutAsync(command, ct).ConfigureAwait(false);
    }
}
