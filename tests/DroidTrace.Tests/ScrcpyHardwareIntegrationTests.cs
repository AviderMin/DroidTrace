using DroidTrace.Core.Adb;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Tests;

/// <summary>
/// 真机集成测试：需设置环境变量 DROIDTRACE_IT_DEVICE（序列号）与可选 DROIDTRACE_SCRCPY_SERVER。
/// 未配置时返回 Inconclusive，不阻塞常规 CI。
/// </summary>
[TestClass]
public sealed class ScrcpyHardwareIntegrationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ReceivesVideoFrames_WhenDeviceConfigured()
    {
        var serial = Environment.GetEnvironmentVariable("DROIDTRACE_IT_DEVICE");
        var serverPath = Environment.GetEnvironmentVariable("DROIDTRACE_SCRCPY_SERVER")
            ?? @"D:\Applications\scrcpy-win64-v5.1\scrcpy-server";

        if (string.IsNullOrWhiteSpace(serial) || !File.Exists(serverPath))
        {
            Assert.Inconclusive("未配置真机或 scrcpy-server，跳过集成测试。");
            return;
        }

        var adb = new AdbClient();
        await adb.EnsureServerAsync();
        var device = (await adb.GetDevicesAsync())
            .FirstOrDefault(d => d.IsOnline && string.Equals(d.Serial, serial, StringComparison.Ordinal));
        if (device is null)
        {
            Assert.Inconclusive($"设备 {serial} 不在线，跳过。");
            return;
        }

        var options = ScrcpyOptions.Balanced720;
        if (Environment.GetEnvironmentVariable("DROIDTRACE_SCRCPY_CONTROL") == "0")
            options = options with { Control = false };

        await using var session = new ScrcpySession(adb, device.Serial, device.TransportId, serverPath, options);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            await session.ConnectVideoAsync(cts.Token);

            var frames = 0;
            var config = 0;
            var sessionPackets = 0;
            var totalBytes = 0;
            await foreach (var packet in session.ReadPacketsAsync(cts.Token))
            {
                if (packet.IsSession)
                {
                    sessionPackets++;
                    continue;
                }
                frames++;
                totalBytes += packet.Size;
                if (packet.IsConfig)
                    config++;
                if (frames >= 6)
                    break;
            }

            TestContext.WriteLine(
                $"device={session.DeviceName} codec={session.Handshake?.CodecId} size={session.VideoWidth}x{session.VideoHeight} " +
                $"frames={frames} config={config} sessionPackets={sessionPackets} bytes={totalBytes}");
            if (session.ServerLogPath is { } log && File.Exists(log))
                TestContext.WriteLine(File.ReadAllText(log));

            Assert.IsTrue(frames >= 1, "至少应收到一个视频帧");
            Assert.IsTrue(totalBytes > 0, "视频帧应有字节");
        }
        catch
        {
            if (session.ServerLogPath is { } log && File.Exists(log))
                TestContext.WriteLine("=== scrcpy-server log ===" + Environment.NewLine + File.ReadAllText(log));
            throw;
        }
    }
}