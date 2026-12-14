using System.Diagnostics;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 管理 adb server 的启动。仅在探测到 5037 未监听时启动一次，
/// 避免桌面工具频繁起停 adb.exe 子进程（性能红线）。
/// </summary>
public static class AdbServer
{
    public static string? AdbPath { get; set; } = AdbServerLocator.Locate();

    /// <summary>启动 adb server（若已在运行则无操作）。</summary>
    public static async Task StartAsync(CancellationToken ct = default)
    {
        var adb = AdbPath ?? throw new AdbException(
            "未找到 adb.exe。请设置环境变量 DROIDTRACE_ADB 指向 adb，或将 platform-tools 加入 PATH。");

        var psi = new ProcessStartInfo(adb, "start-server")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi)
            ?? throw new AdbException("无法启动 adb server 进程。");
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var err = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            throw new AdbException($"adb start-server 失败(exit {process.ExitCode}): {err}");
        }
    }
}
