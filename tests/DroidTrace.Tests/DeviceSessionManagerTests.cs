using DroidTrace.Core.Adb;

namespace DroidTrace.Tests;

[TestClass]
public sealed class DeviceSessionManagerTests
{
    private static async IAsyncEnumerable<AdbDevice[]> EmptyTracker()
    {
        await Task.CompletedTask;
        yield break;
    }

    private static DeviceSessionManager CreateManager(string workRoot)
    {
        var probe = new Func<AdbDevice, CancellationToken, Task<DeviceInfo?>>(
            (_, _) => Task.FromResult<DeviceInfo?>(new DeviceInfo("S1", "Pixel", "14")));
        return new DeviceSessionManager(_ => EmptyTracker(), probe, workRoot);
    }

    private static AdbDevice Usb(int tid, string serial) =>
        new() { Serial = serial, TransportId = tid, State = AdbDeviceState.Device, TransportType = AdbTransportType.Usb };

    private static AdbDevice Wireless(int tid, string serial) =>
        new() { Serial = serial, TransportId = tid, State = AdbDeviceState.Device, TransportType = AdbTransportType.WirelessTcpIp };

    [TestMethod]
    public async Task AggregatesSameMachine_AndPrefersUsb()
    {
        var root = Path.Combine(Path.GetTempPath(), "dt_sess_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var mgr = CreateManager(root);
        try
        {
            await mgr.ApplySnapshotAsync(new[] { Usb(1, "usb123"), Wireless(2, "192.168.1.5:5555") });

            Assert.HasCount(2, mgr.Sessions);
            Assert.HasCount(1, mgr.GetPhysicalDevices());

            var physical = mgr.GetPhysicalDevices()[0];
            Assert.AreEqual("S1", physical.SerialNo);
            Assert.IsTrue(physical.IsMultiLink);
            Assert.AreEqual(AdbTransportType.Usb, physical.Preferred.TransportType);
            Assert.AreEqual(1, physical.Preferred.TransportId);
        }
        finally
        {
            await mgr.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task OfflineIsolates_OnlyRemovesThatTransport()
    {
        var root = Path.Combine(Path.GetTempPath(), "dt_sess_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var mgr = CreateManager(root);
        try
        {
            int offline = 0;
            mgr.DeviceOffline += _ => offline++;

            await mgr.ApplySnapshotAsync(new[] { Usb(1, "usb123"), Wireless(2, "192.168.1.5:5555") });
            var usb = mgr.Sessions.First(s => s.TransportId == 1);
            var wifi = mgr.Sessions.First(s => s.TransportId == 2);

            // USB 拔线，仅保留无线
            await mgr.ApplySnapshotAsync(new[] { Wireless(2, "192.168.1.5:5555") });

            Assert.AreEqual(1, offline);
            Assert.HasCount(1, mgr.Sessions);
            Assert.IsFalse(usb.IsActive);
            Assert.IsTrue(wifi.IsActive);
            Assert.IsFalse(wifi.Token.IsCancellationRequested, "其他设备的取消令牌不得被连带取消");
        }
        finally
        {
            await mgr.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task SelectLink_ByPreference()
    {
        var root = Path.Combine(Path.GetTempPath(), "dt_sess_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var mgr = CreateManager(root);
        try
        {
            await mgr.ApplySnapshotAsync(new[] { Usb(1, "usb123"), Wireless(2, "192.168.1.5:5555") });

            Assert.AreEqual(1, mgr.SelectLink("S1")!.TransportId);
            Assert.AreEqual(2, mgr.SelectLink("S1", AdbTransportType.WirelessTcpIp)!.TransportId);
        }
        finally
        {
            await mgr.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task CleanupHooks_RunReverseOrder_OnlyOnce_AndSwallowExceptions()
    {
        var root = Path.Combine(Path.GetTempPath(), "dt_sess_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var mgr = CreateManager(root);
        try
        {
            await mgr.ApplySnapshotAsync(new[] { Usb(1, "usb123") });
            var ctx = mgr.Sessions.Single();

            var order = new List<string>();
            ctx.AddCleanup(_ => { order.Add("A"); return Task.CompletedTask; });
            ctx.AddCleanup(_ => { order.Add("B"); return Task.CompletedTask; });
            ctx.AddCleanup(_ => throw new InvalidOperationException("boom")); // 异常钩子不应影响其它

            // 下线触发 DisposeAsync → 逆序执行钩子
            await mgr.ApplySnapshotAsync(Array.Empty<AdbDevice>());

            CollectionAssert.AreEqual(new[] { "B", "A" }, order);
            Assert.IsFalse(ctx.IsActive);

            // 幂等：再次 Dispose 不重复执行
            await ctx.DisposeAsync();
            Assert.HasCount(2, order);
        }
        finally
        {
            await mgr.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task DisposeDuringProbe_DoesNotLeakSessionOrFireOnline()
    {
        var root = Path.Combine(Path.GetTempPath(), "dt_sess_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var probeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var onlineCount = 0;

        var mgr = new DeviceSessionManager(
            _ => EmptyTracker(),
            async (_, _) =>
            {
                probeEntered.TrySetResult();
                await releaseProbe.Task;
                return new DeviceInfo("S1", "Pixel", "14");
            },
            root);
        mgr.DeviceOnline += _ => Interlocked.Increment(ref onlineCount);

        try
        {
            var applyTask = mgr.ApplySnapshotAsync(new[] { Usb(1, "usb123") });
            await probeEntered.Task;

            // 在 _probe 挂起期间销毁管理器
            await mgr.DisposeAsync();
            releaseProbe.TrySetResult();
            await applyTask;

            Assert.AreEqual(0, onlineCount, "已销毁的管理器不得触发 DeviceOnline");
            Assert.IsEmpty(mgr.Sessions, "已销毁的管理器不得残留会话");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
