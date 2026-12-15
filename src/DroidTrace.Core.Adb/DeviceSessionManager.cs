namespace DroidTrace.Core.Adb;

/// <summary>物理设备基础信息（跨连接聚合用）。</summary>
public sealed record DeviceInfo(string SerialNo, string? Model, string? AndroidVersion);

/// <summary>
/// 单个 transport_id 的会话上下文：独立 CancellationTokenSource、独立工作目录、独立清理钩子。
/// 某台设备拔线只取消本上下文，不影响其他设备。
/// </summary>
public sealed class DeviceSessionContext : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Func<CancellationToken, Task>> _cleanup = new();
    private readonly object _gate = new();

    internal DeviceSessionContext(AdbDevice device, DeviceInfo info, string workDir)
    {
        TransportId = device.TransportId;
        Serial = device.Serial;
        TransportType = device.TransportType;
        Info = info;
        WorkDir = workDir;
    }

    public int TransportId { get; }
    public string Serial { get; }
    public AdbTransportType TransportType { get; }
    public DeviceInfo Info { get; }
    public string WorkDir { get; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;
    private bool _isActive = true;
    public bool IsActive
    {
        get { lock (_gate) return _isActive; }
    }
    public CancellationToken Token => _cts.Token;

    /// <summary>注册清理钩子（停止采集、清理远端残留等），取消/销毁时逆序执行。</summary>
    public void AddCleanup(Func<CancellationToken, Task> hook)
    {
        lock (_gate) _cleanup.Add(hook);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (!_isActive)
                return;
            _isActive = false;
        }

        // 仅取消、不 Dispose CTS：Dispose 后再读取 Token 会抛 ObjectDisposedException，交由 GC 回收。
        try { _cts.Cancel(); } catch { /* ignore */ }

        Func<CancellationToken, Task>[] hooks;
        lock (_gate)
        {
            hooks = _cleanup.ToArray();
            _cleanup.Clear();
        }
        for (var i = hooks.Length - 1; i >= 0; i--)
        {
            try { await hooks[i](CancellationToken.None).ConfigureAwait(false); }
            catch { /* 清理尽力而为 */ }
        }
    }
}

/// <summary>同一物理机（相同 ro.serialno）的多条链路聚合视图，默认优先 USB。</summary>
public sealed record PhysicalDevice(string SerialNo, IReadOnlyList<DeviceSessionContext> Links)
{
    public DeviceSessionContext Preferred
        => Links.FirstOrDefault(l => l.TransportType == AdbTransportType.Usb) ?? Links[0];

    public bool IsMultiLink => Links.Count > 1;
}

/// <summary>
/// 多设备会话管理器：消费 host:track-devices-l，按 transport_id 维护会话，
/// 同机 USB+无线聚合、互不串流；设备下线只清理自身。
/// </summary>
public sealed class DeviceSessionManager : IAsyncDisposable
{
    private readonly Func<CancellationToken, IAsyncEnumerable<AdbDevice[]>> _trackerFactory;
    private readonly Func<AdbDevice, CancellationToken, Task<DeviceInfo?>> _probe;
    private readonly string _workRoot;
    private readonly Dictionary<int, DeviceSessionContext> _sessions = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private bool _disposed;

    public event Action<DeviceSessionContext>? DeviceOnline;
    public event Action<DeviceSessionContext>? DeviceOffline;

    public DeviceSessionManager(
        Func<CancellationToken, IAsyncEnumerable<AdbDevice[]>> trackerFactory,
        Func<AdbDevice, CancellationToken, Task<DeviceInfo?>> probe,
        string workRoot)
    {
        _trackerFactory = trackerFactory;
        _probe = probe;
        _workRoot = workRoot;
    }

    /// <summary>基于 AdbClient 的默认探测：查询 ro.serialno / model / 版本。</summary>
    public static Func<AdbDevice, CancellationToken, Task<DeviceInfo?>> CreateAdbProbe(AdbClient client)
    {
        return async (device, ct) =>
        {
            try
            {
                // 合并为单条 shell，避免每设备 3 次独立连接。
                var output = await client.ShellAsync(
                    device.TransportId,
                    "getprop ro.serialno; getprop ro.product.model; getprop ro.build.version.release",
                    ct).ConfigureAwait(false);
                var lines = output.Replace("\r\n", "\n").Split('\n');
                var serialno = lines.Length > 0 ? lines[0].Trim() : string.Empty;
                var model = lines.Length > 1 ? lines[1].Trim() : string.Empty;
                var version = lines.Length > 2 ? lines[2].Trim() : string.Empty;
                return new DeviceInfo(
                    string.IsNullOrWhiteSpace(serialno) ? device.Serial : serialno,
                    string.IsNullOrWhiteSpace(model) ? device.Model : model,
                    version);
            }
            catch
            {
                return new DeviceInfo(device.Serial, device.Model, null);
            }
        };
    }

    public IReadOnlyList<DeviceSessionContext> Sessions
    {
        get { lock (_gate) return _sessions.Values.ToArray(); }
    }

    /// <summary>对一帧设备快照做差分：新增上线、下线清理。测试可直接调用。</summary>
    public async Task ApplySnapshotAsync(IReadOnlyList<AdbDevice> snapshot, CancellationToken ct = default)
    {
        await _applyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed))
                return;

            var online = snapshot.Where(d => d.State == AdbDeviceState.Device).ToList();
            var onlineIds = online.Select(d => d.TransportId).ToHashSet();

            // 1) 下线：仅移除并清理消失的 transport_id
            var removed = new List<DeviceSessionContext>();
            lock (_gate)
            {
                foreach (var id in _sessions.Keys.ToArray())
                {
                    if (!onlineIds.Contains(id))
                    {
                        removed.Add(_sessions[id]);
                        _sessions.Remove(id);
                    }
                }
            }
            foreach (var ctx in removed)
            {
                await ctx.DisposeAsync().ConfigureAwait(false);
                DeviceOffline?.Invoke(ctx);
            }

            // 2) 上线：新增的 transport_id 建立独立上下文
            foreach (var device in online)
            {
                bool exists;
                lock (_gate) exists = _sessions.ContainsKey(device.TransportId);
                if (exists)
                    continue;

                var info = await _probe(device, ct).ConfigureAwait(false)
                           ?? new DeviceInfo(device.Serial, device.Model, null);
                var workDir = Path.Combine(_workRoot, $"transport_{device.TransportId}");
                Directory.CreateDirectory(workDir);
                var ctx = new DeviceSessionContext(device, info, workDir);

                var added = false;
                lock (_gate)
                {
                    if (!Volatile.Read(ref _disposed) && !_sessions.ContainsKey(device.TransportId))
                    {
                        _sessions[device.TransportId] = ctx;
                        added = true;
                    }
                }
                if (added)
                    DeviceOnline?.Invoke(ctx);
                else
                    await ctx.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _applyGate.Release();
        }
    }

    /// <summary>按物理机聚合（相同 ro.serialno 归并），USB 链路排在前面。</summary>
    public IReadOnlyList<PhysicalDevice> GetPhysicalDevices()
    {
        lock (_gate)
        {
            return _sessions.Values
                .GroupBy(s => s.Info.SerialNo)
                .Select(g => new PhysicalDevice(
                    g.Key,
                    g.OrderBy(s => s.TransportType == AdbTransportType.Usb ? 0 : 1).ToArray()))
                .ToArray();
        }
    }

    /// <summary>按物理机选链路：默认优先 USB，也可指定走无线。</summary>
    public DeviceSessionContext? SelectLink(string serialNo, AdbTransportType? prefer = null)
    {
        var physical = GetPhysicalDevices().FirstOrDefault(p => p.SerialNo == serialNo);
        if (physical is null)
            return null;
        if (prefer is null)
            return physical.Preferred;
        return physical.Links.FirstOrDefault(l => l.TransportType == prefer.Value) ?? physical.Preferred;
    }

    /// <summary>常驻监听：断线自动重连。</summary>
    public async Task RunAsync(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested && !Volatile.Read(ref _disposed))
        {
            try
            {
                await foreach (var snapshot in _trackerFactory(ct).WithCancellation(ct).ConfigureAwait(false))
                    await ApplySnapshotAsync(snapshot, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 监听断开，退避后重连
            }

            if (ct.IsCancellationRequested)
                break;
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _disposed))
            return;
        Volatile.Write(ref _disposed, true);

        DeviceSessionContext[] all;
        lock (_gate)
        {
            all = _sessions.Values.ToArray();
            _sessions.Clear();
        }
        foreach (var ctx in all)
            await ctx.DisposeAsync().ConfigureAwait(false);
    }
}
