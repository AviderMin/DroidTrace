using System.Diagnostics;
using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// scrcpy-server 生命周期管理：推送、启动、清理。
/// 说明：视频流接收、H.264/H.265 硬解渲染与本地直录封装由 PC 端媒体层实现，
/// 此处仅负责设备侧进程编排，媒体管线以 TODO 标注对接点。
/// </summary>
public sealed class ScrcpyServerManager : IAsyncDisposable
{
    private readonly AdbClient _client;
    private readonly string _serial;
    private readonly int _transportId;
    private readonly string _localServerPath;
    private Process? _serverProcess;

    public ScrcpyServerManager(AdbClient client, string serial, int transportId, string localServerPath)
    {
        _client = client;
        _serial = serial;
        _transportId = transportId;
        _localServerPath = localServerPath;
    }

    /// <summary>把 scrcpy-server 推送到设备 /data/local/tmp。</summary>
    public async Task PushServerAsync(CancellationToken ct = default)
    {
        var adb = AdbServer.AdbPath ?? throw new AdbException("未找到 adb.exe，无法推送 scrcpy-server。");
        if (!File.Exists(_localServerPath))
            throw new FileNotFoundException("未找到本地 scrcpy-server 二进制。", _localServerPath);

        var psi = new ProcessStartInfo(adb) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(_serial);
        psi.ArgumentList.Add("push");
        psi.ArgumentList.Add(_localServerPath);
        psi.ArgumentList.Add(ScrcpyArgs.RemoteServerPath);
        await RunAdbAsync(psi, ct).ConfigureAwait(false);
    }

    /// <summary>启动设备端 scrcpy-server（后台进程，PC 端随后连接视频/控制 socket）。</summary>
    public Task StartAsync(ScrcpyOptions options, CancellationToken ct = default)
    {
        var adb = AdbServer.AdbPath ?? throw new AdbException("未找到 adb.exe，无法启动 scrcpy-server。");
        var psi = new ProcessStartInfo(adb) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(_serial);
        psi.ArgumentList.Add("shell");
        psi.ArgumentList.Add(ScrcpyArgs.BuildLaunchCommand(options));
        _serverProcess = Process.Start(psi) ?? throw new AdbException("无法启动 scrcpy-server 进程。");

        // TODO(media): 读取 server stdout 完成 device 握手，打开 video/control 本地转发 socket，
        // 交由 MediaFoundation/FFmpeg+D3D11 硬解与 SwapChainPanel 渲染；录制时把 H.264/H.265 流 Remux 为 MP4。
        return Task.CompletedTask;
    }

    /// <summary>停止设备端进程并清理临时文件。</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        try { _serverProcess?.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
        _serverProcess?.Dispose();
        _serverProcess = null;

        try
        {
            await _client.ShellAsync(_transportId, "pkill -f com.genymobile.scrcpy.Server", ct).ConfigureAwait(false);
            await _client.ShellAsync(_transportId, $"rm -f {ScrcpyArgs.RemoteServerPath}", ct).ConfigureAwait(false);
        }
        catch (AdbException)
        {
            // 设备已断开时忽略清理失败
        }
    }

    private static async Task RunAdbAsync(ProcessStartInfo psi, CancellationToken ct)
    {
        using var process = Process.Start(psi) ?? throw new AdbException("无法启动 adb 子进程。");
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var err = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            throw new AdbException($"adb 命令失败(exit {process.ExitCode}): {err}");
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
