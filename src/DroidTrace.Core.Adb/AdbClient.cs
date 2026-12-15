using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 直连 127.0.0.1:5037 的原生 ADB 协议客户端。所有方法均使用一次性套接字，
/// 由调用方负责其生命周期（exec 流关闭即断连）。不调用 adb.exe 子进程。
/// </summary>
public sealed class AdbClient
{
    private static readonly Regex InetPattern = new(@"inet\s+(\d{1,3}(?:\.\d{1,3}){3})", RegexOptions.Compiled);

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly string _host;
    private readonly int _port;

    public AdbClient(string host = "127.0.0.1", int port = 5037)
    {
        _host = host;
        _port = port;
    }

    private async Task<TcpClient> ConnectAsync(CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            // 开启 TCP keepalive：僵死对端最终会被 OS 探测并重置，避免长生命周期流永久挂起。
            TryConfigureKeepAlive(client.Client);

            // 连接阶段单独限时：server 卡死时 ConnectAsync 可能无限等待，从而冻结设备列表。
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ConnectTimeout);
            try
            {
                await client.ConnectAsync(_host, _port, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new IOException($"连接 ADB server {_host}:{_port} 超时（{ConnectTimeout.TotalSeconds:0} 秒）。");
            }
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    /// <summary>尽力开启 socket keepalive 并设置探测参数；不支持的平台忽略。</summary>
    private static void TryConfigureKeepAlive(Socket socket)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch
        {
            // 少数平台不支持这些 TCP 选项，KeepAlive 已尽力开启。
        }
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

    /// <summary>打开到指定 transport 的连接（按 transport_id 选择，避免与 serial 冲突）。</summary>
    public async Task<AdbDeviceConnection> OpenTransportAsync(int transportId, CancellationToken ct = default)
    {
        var client = await ConnectAsync(ct).ConfigureAwait(false);
        try
        {
            var stream = client.GetStream();
            // 按 transport_id 选择设备必须用 host:transport-id:，host:transport: 会把参数当作序列号。
            await AdbIo.SendRequestAsync(stream, $"host:transport-id:{transportId}", ct).ConfigureAwait(false);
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

    /// <summary>在指定 transport 上执行原始输出命令，返回二进制流（exec:，避免 \r\n 污染）。</summary>
    public async Task<Stream> ExecOutAsync(int transportId, string command, CancellationToken ct = default)
    {
        // 不释放 conn：返回的流拥有底层套接字，关闭流时一并断连。
        var conn = await OpenTransportAsync(transportId, ct).ConfigureAwait(false);
        try
        {
            return await conn.ExecOutAsync(command, ct).ConfigureAwait(false);
        }
        catch
        {
            // exec 请求本身失败（如服务端 FAIL）时，连接不会被流持有，必须在此释放。
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>在指定 transport 上开启 sync 会话。</summary>
    public async Task<Stream> OpenServiceAsync(int transportId, string service, CancellationToken ct = default)
    {
        var conn = await OpenTransportAsync(transportId, ct).ConfigureAwait(false);
        try
        {
            return await conn.OpenServiceAsync(service, ct).ConfigureAwait(false);
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>在指定 transport 上开启 sync 会话。</summary>
    public async Task<AdbSyncClient> OpenSyncAsync(int transportId, CancellationToken ct = default)
    {
        var conn = await OpenTransportAsync(transportId, ct).ConfigureAwait(false);
        try
        {
            return await conn.StartSyncAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // ---------------- 无线 ADB 主机协议 ----------------

    /// <summary>无线连接 host:connect:{host}:{port}。</summary>
    public async Task<AdbConnectResult> ConnectAsync(string host, int port, CancellationToken ct = default)
    {
        var (ok, message) = await HostServiceAsync($"host:connect:{FormatHostPort(host, port)}", ct).ConfigureAwait(false);
        return AdbProtocol.ParseConnectResponse(message, ok);
    }

    /// <summary>无线断开 host:disconnect:{host}:{port}。</summary>
    public async Task<AdbConnectResult> DisconnectAsync(string host, int port, CancellationToken ct = default)
    {
        var (ok, message) = await HostServiceAsync($"host:disconnect:{FormatHostPort(host, port)}", ct).ConfigureAwait(false);
        return AdbProtocol.ParseConnectResponse(message, ok);
    }

    /// <summary>Android 11+ 无线调试配对 host:pair:{code}:{host}:{port}。</summary>
    public async Task<AdbPairResult> PairAsync(string host, int port, string pairingCode, CancellationToken ct = default)
    {
        var (ok, message) = await HostServiceAsync($"host:pair:{pairingCode}:{FormatHostPort(host, port)}", ct).ConfigureAwait(false);
        return AdbProtocol.ParsePairResponse(message, ok);
    }

    /// <summary>局域网 mDNS 发现 host:mdns:services。</summary>
    public async Task<IReadOnlyList<MdnsService>> ListMdnsServicesAsync(CancellationToken ct = default)
    {
        var (ok, message) = await HostServiceAsync("host:mdns:services", ct).ConfigureAwait(false);
        return ok ? AdbProtocol.ParseMdnsServices(message) : Array.Empty<MdnsService>();
    }

    /// <summary>USB 一键切换无线：先选 transport 再发 tcpip:{port}。</summary>
    public async Task<AdbConnectResult> EnableTcpIpAsync(int transportId, int port = 5555, CancellationToken ct = default)
    {
        await using var conn = await OpenTransportAsync(transportId, ct).ConfigureAwait(false);
        var message = await conn.ExecServiceTextAsync($"tcpip:{port}", ct).ConfigureAwait(false);
        var ok = !message.Contains("cannot", StringComparison.OrdinalIgnoreCase)
                 && !message.Contains("failed", StringComparison.OrdinalIgnoreCase);
        return new AdbConnectResult(ok ? AdbConnectStatus.Success : AdbConnectStatus.Failed, message.Trim());
    }

    /// <summary>获取设备局域网 IP（wlan0）。</summary>
    public async Task<string?> GetDeviceIpAsync(int transportId, CancellationToken ct = default)
    {
        try
        {
            var text = await ShellAsync(transportId, "ip -f inet addr show wlan0 2>/dev/null", ct).ConfigureAwait(false);
            var match = InetPattern.Match(text);
            if (match.Success)
                return match.Groups[1].Value;
            var fallback = (await ShellAsync(transportId, "getprop dhcp.wlan0.ipaddress", ct).ConfigureAwait(false)).Trim();
            return string.IsNullOrWhiteSpace(fallback) ? null : fallback;
        }
        catch (AdbException)
        {
            return null;
        }
    }

    private async Task<(bool Ok, string Message)> HostServiceAsync(string service, CancellationToken ct)
    {
        using var client = await ConnectAsync(ct).ConfigureAwait(false);
        var stream = client.GetStream();
        await AdbIo.SendRequestAsync(stream, service, ct).ConfigureAwait(false);
        return await AdbIo.ReadStatusMessageAsync(stream, ct).ConfigureAwait(false);
    }

    private static string FormatHostPort(string host, int port)
    {
        if (host.Contains(':') && !host.StartsWith('['))
            return $"[{host}]:{port}";
        return $"{host}:{port}";
    }
    public async Task<string> TapAsync(int transportId, int x, int y, CancellationToken ct = default)
        => EnsureInjected(await ShellAsync(transportId, AdbInput.Tap(x, y), ct).ConfigureAwait(false));

    public async Task<string> SwipeAsync(int transportId, int x1, int y1, int x2, int y2, int durationMs = 200, CancellationToken ct = default)
        => EnsureInjected(await ShellAsync(transportId, AdbInput.Swipe(x1, y1, x2, y2, durationMs), ct).ConfigureAwait(false));

    public async Task<string> LongPressAsync(int transportId, int x, int y, int durationMs = 600, CancellationToken ct = default)
        => EnsureInjected(await ShellAsync(transportId, AdbInput.LongPress(x, y, durationMs), ct).ConfigureAwait(false));

    public async Task<string> KeyEventAsync(int transportId, int keyCode, CancellationToken ct = default)
        => EnsureInjected(await ShellAsync(transportId, AdbInput.KeyEvent(keyCode), ct).ConfigureAwait(false));

    public async Task<string> InputTextAsync(int transportId, string text, CancellationToken ct = default)
        => EnsureInjected(await ShellAsync(transportId, AdbInput.Text(text), ct).ConfigureAwait(false));

    /// <summary>设备侧拒绝注入（小米/MIUI 需开启「USB 调试(安全设置)」）时给出可操作提示。</summary>
    private static string EnsureInjected(string output)
    {
        if (output.Contains("INJECT_EVENTS", StringComparison.OrdinalIgnoreCase)
            || output.Contains("SecurityException", StringComparison.OrdinalIgnoreCase))
        {
            throw new AdbException(
                "设备禁止模拟输入：请在开发者选项开启「USB 调试(安全设置) / 允许模拟点击」后重试（小米/MIUI 必须）。");
        }
        return output;
    }
}
