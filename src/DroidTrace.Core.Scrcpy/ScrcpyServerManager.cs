using System.Diagnostics;
using DroidTrace.Core.Adb;

namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// scrcpy-server 生命周期管理：推送（原生 sync 协议，不调用 adb.exe push）、启动、清理。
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

    /// <summary>最近一次启动的 server 日志路径（stdout/stderr），便于诊断。</summary>
    public string? LastLogPath { get; private set; }

    /// <summary>当设备端 scrcpy-server 输出 ERROR 级别日志时触发（如小米未开启安全设置导致 INJECT_EVENTS 失败）。</summary>
    public event Action<string>? ServerErrorReceived;

    public ScrcpyServerManager(AdbClient client, string serial, int transportId, string localServerPath)
    {
        _client = client;
        _serial = serial;
        _transportId = transportId;
        _localServerPath = localServerPath;
    }

    /// <summary>把 scrcpy-server 推送到设备 /data/local/tmp（走原生 sync，SEND 分片 ≤64KB）。</summary>
    public async Task PushServerAsync(CancellationToken ct = default)
    {
        if (!File.Exists(_localServerPath))
            throw new FileNotFoundException("未找到本地 scrcpy-server 二进制。", _localServerPath);

        await using var sync = await _client.OpenSyncAsync(_transportId, ct).ConfigureAwait(false);
        await using var stream = File.OpenRead(_localServerPath);
        await sync.SendAsync(ScrcpyArgs.RemoteServerPath, stream, AdbSyncClient.Mode0644, DateTimeOffset.Now, ct)
            .ConfigureAwait(false);
    }

    /// <summary>启动设备端 scrcpy-server（后台进程，PC 端随后连接视频/控制 socket）。</summary>
    public Task StartAsync(ScrcpyOptions options, CancellationToken ct = default)
    {
        // 重复启动前先回收旧进程，避免句柄泄漏。
        if (_serverProcess is not null)
        {
            try { _serverProcess.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            _serverProcess.Dispose();
            _serverProcess = null;
        }

        var adb = AdbServer.AdbPath ?? AdbServerLocator.Locate() ?? throw new AdbException("未找到 adb.exe，无法启动 scrcpy-server。");
        var psi = new ProcessStartInfo(adb) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(_serial);
        psi.ArgumentList.Add("shell");
        psi.ArgumentList.Add(ScrcpyArgs.BuildLaunchCommand(options));
        _serverProcess = Process.Start(psi) ?? throw new AdbException("无法启动 scrcpy-server 进程。");

        // 持续排空 stdout/stderr，避免长时间投屏时管道写满阻塞设备端进程；同时落盘便于诊断。
        LastLogPath = Path.Combine(Path.GetTempPath(), "DroidTrace", $"scrcpy-server-{_transportId}.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LastLogPath)!);
            File.WriteAllText(LastLogPath, string.Empty);
        }
        catch { LastLogPath = null; }

        var logPath = LastLogPath;
        _serverProcess.OutputDataReceived += (_, e) => HandleServerLine(logPath, e.Data);
        _serverProcess.ErrorDataReceived += (_, e) => HandleServerLine(logPath, e.Data);
        _serverProcess.BeginOutputReadLine();
        _serverProcess.BeginErrorReadLine();

        return Task.CompletedTask;
    }

    private void HandleServerLine(string? path, string? line)
    {
        if (line is null)
            return;
        if (path is not null)
        {
            try { File.AppendAllText(path, line + Environment.NewLine); } catch { /* 日志失败忽略 */ }
        }
        if (line.Contains("ERROR:", StringComparison.OrdinalIgnoreCase))
        {
            try { ServerErrorReceived?.Invoke(line); } catch { }
        }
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
        catch (Exception ex)
        {
            // 设备已断开或 Dispose 期间异常时忽略清理失败，仅记录。
            Debug.WriteLine(ex);
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
