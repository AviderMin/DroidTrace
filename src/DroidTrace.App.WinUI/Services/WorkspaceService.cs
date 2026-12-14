using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;

namespace DroidTrace.App.WinUI.Services;

/// <summary>
/// 工作区服务：在 MVU 之外托管 <see cref="AdbClient"/>、<see cref="DeviceSessionManager"/> 与多设备独立采集。
/// 日志按 transport_id 隔离并在后台线程尾随读盘；UI 只通过 <see cref="Snapshot"/> 拉取轻量快照。
/// </summary>
public sealed class WorkspaceService : IAsyncDisposable
{
    private readonly AdbClient _adb = new();
    private readonly DeviceSessionManager _devices;
    private readonly CaptureCoordinator _coordinator;
    private readonly string _workRoot;

    private readonly object _gate = new();
    private readonly Dictionary<int, ActiveCapture> _captures = new();
    private readonly Dictionary<int, CaptureMode> _captureMode = new();
    private readonly Dictionary<int, List<LogRow>> _deviceLogs = new();
    private long _seq;
    private int? _selectedTid;
    private string? _lastScreenshot;
    private ExportVm? _lastExport;
    private bool _isBusy;
    private string? _busyText;
    private string? _noticeText;
    private bool _noticeIsError;

    private CancellationTokenSource? _managerCts;
    private Task? _managerTask;
    private CancellationTokenSource? _tailCts;
    private Task? _tailTask;

    private const int RingCapacity = 5000;
    private const int SnapshotLogCap = 3000;

    public WorkspaceService()
    {
        _workRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DroidTrace");
        Directory.CreateDirectory(_workRoot);
        _coordinator = new CaptureCoordinator(_adb);
        _devices = new DeviceSessionManager(
            ct => _adb.TrackDevicesAsync(ct),
            DeviceSessionManager.CreateAdbProbe(_adb),
            _workRoot);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { DisposeAsync().AsTask().Wait(3000); } catch { }
        };
    }

    public string WorkRoot => _workRoot;
    public CapturePreset Preset { get; set; } = CapturePreset.MaxCapability;
    public bool RedactEnabled { get; set; } = true;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        StartTailLoop();
        try
        {
            await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
            var initial = await _adb.GetDevicesAsync(ct).ConfigureAwait(false);
            await _devices.ApplySnapshotAsync(initial, ct).ConfigureAwait(false);
            EnsureManagerRunning();
        }
        catch (Exception ex)
        {
            SetNotice($"ADB 服务暂未就绪：{ex.Message}", isError: true);
        }
    }

    private void EnsureManagerRunning()
    {
        if (_managerTask is { IsCompleted: false })
            return;
        _managerCts?.Dispose();
        _managerCts = new CancellationTokenSource();
        _managerTask = _devices.RunAsync(_managerCts.Token);
    }

    private void StartTailLoop()
    {
        if (_tailTask is { IsCompleted: false })
            return;
        _tailCts = new CancellationTokenSource();
        var token = _tailCts.Token;
        _tailTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                    TailAll();
            }
            catch (OperationCanceledException)
            {
                // 正常退出
            }
        }, token);
    }

    // ---------------- 选择与状态提示 ----------------

    public void SelectDevice(int transportId)
    {
        lock (_gate) _selectedTid = transportId;
    }

    public void SelectLink(int transportId) => SelectDevice(transportId);

    public void SetNotice(string text, bool isError = false)
    {
        lock (_gate)
        {
            _noticeText = text;
            _noticeIsError = isError;
        }
    }

    public void DismissNotice()
    {
        lock (_gate)
        {
            _noticeText = null;
            _noticeIsError = false;
        }
    }

    private int? ResolveSelected()
    {
        lock (_gate)
        {
            if (_selectedTid is { } tid && _devices.Sessions.Any(s => s.TransportId == tid))
                return tid;
            var first = _devices.GetPhysicalDevices().FirstOrDefault();
            var link = first?.Preferred.TransportId;
            if (link is { } t)
            {
                _selectedTid = t;
                return t;
            }
            _selectedTid = null;
            return null;
        }
    }

    // ---------------- 轻量轮询与后台尾随 ----------------

    /// <summary>由 UI 定时器调用：仅更新设备选择解析，绝不在 UI 线程读取磁盘日志。</summary>
    public void Poll() => ResolveSelected();

    private void TailAll()
    {
        ActiveCapture[] caps;
        lock (_gate) caps = _captures.Values.ToArray();
        foreach (var cap in caps)
            Tail(cap);
    }

    private void Tail(ActiveCapture cap)
    {
        lock (cap.FileSync)
        {
            try
            {
                if (!File.Exists(cap.LogFile))
                    return;
                using var fs = new FileStream(cap.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length <= cap.LogOffset)
                    return;
                fs.Seek(cap.LogOffset, SeekOrigin.Begin);
                using var sr = new StreamReader(fs);
                var batch = new List<LogRow>();
                while (sr.ReadLine() is { } line)
                {
                    if (TryBuildLogRow(line, cap, out var row))
                        batch.Add(row);
                }
                cap.LogOffset = fs.Length;
                cap.Bytes = fs.Length;

                if (batch.Count > 0)
                    AppendDeviceLogs(cap.TransportId, batch);
            }
            catch
            {
                // 文件正在写入或轮转，下次再读
            }
        }
    }

    private bool TryBuildLogRow(string line, ActiveCapture cap, out LogRow row)
    {
        if (string.IsNullOrEmpty(line))
        {
            row = null!;
            return false;
        }

        foreach (var _ in cap.Anomaly.Scan(line))
            cap.AnomalyCount++;

        var entry = LogcatParser.ParseThreadTime(line);
        row = entry is null
            ? new LogRow(Interlocked.Increment(ref _seq), DateTime.Now.ToString("HH:mm:ss.fff"), "?", "", line)
            : new LogRow(Interlocked.Increment(ref _seq), entry.Timestamp.ToString("HH:mm:ss.fff"),
                entry.Level, entry.Tag, entry.Message);
        return true;
    }

    private void AppendDeviceLogs(int transportId, List<LogRow> batch)
    {
        lock (_gate)
        {
            if (!_deviceLogs.TryGetValue(transportId, out var list))
            {
                list = new List<LogRow>(Math.Min(RingCapacity, batch.Count + 64));
                _deviceLogs[transportId] = list;
            }
            list.AddRange(batch);
            if (list.Count > RingCapacity)
                list.RemoveRange(0, list.Count - RingCapacity);
        }
    }

    public void ClearLogs()
    {
        var tid = ResolveSelected();
        if (tid is null)
            return;
        lock (_gate)
        {
            if (_deviceLogs.TryGetValue(tid.Value, out var list))
                list.Clear();
        }
    }

    public void PreviewScreenshot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            SetNotice("该打点截图文件不存在或已被清理。", isError: true);
            return;
        }
        lock (_gate) _lastScreenshot = path;
    }

    // ---------------- 快照与筛选 ----------------

    public UiSnapshot Snapshot()
    {
        lock (_gate)
        {
            var selected = _selectedTid;
            var phys = _devices.GetPhysicalDevices();
            var devices = new List<DeviceVm>(phys.Count);
            foreach (var p in phys)
            {
                var selLink = p.Links.FirstOrDefault(l => l.TransportId == selected) ?? p.Preferred;
                var links = p.Links
                    .Select(l => new DeviceLinkVm(l.TransportId, l.TransportType, l.Serial, l.TransportId == selLink.TransportId))
                    .ToArray();
                var recording = p.Links.Any(l => _captures.ContainsKey(l.TransportId));
                var mode = p.Links.Any(l => _captureMode.TryGetValue(l.TransportId, out var m) && m == CaptureMode.Root)
                    ? "ROOT" : "ADB";
                devices.Add(new DeviceVm(
                    p.SerialNo,
                    p.Preferred.Info.Model ?? "Android 设备",
                    p.Preferred.Info.AndroidVersion ?? "—",
                    mode,
                    selLink.TransportId,
                    selLink.Serial,
                    selLink.TransportType,
                    links,
                    recording,
                    selLink.TransportId == selected));
            }

            ActiveCapture? active = selected is { } st && _captures.TryGetValue(st, out var a) ? a : null;
            List<LogRow>? devLogs = selected is { } lid && _deviceLogs.TryGetValue(lid, out var dl) ? dl : null;
            var totalLogs = devLogs?.Count ?? 0;
            var logs = devLogs is null || devLogs.Count == 0
                ? Array.Empty<LogRow>()
                : devLogs.Count <= SnapshotLogCap
                    ? devLogs.ToArray()
                    : devLogs.GetRange(devLogs.Count - SnapshotLogCap, SnapshotLogCap).ToArray();

            var jobs = active?.Runner.Results
                .OrderBy(r => r.JobId)
                .Select(r => new JobVm(r.JobId, r.Status.ToString(), r.BytesWritten, r.DurationMs, r.ErrorMessage))
                .ToArray() ?? Array.Empty<JobVm>();

            var markers = active?.Markers.Snapshot()
                .Select(m => new MarkerVm(m.Label, (long)m.Elapsed.TotalMilliseconds, m.ScreenshotPath, m.WallClock))
                .ToArray() ?? Array.Empty<MarkerVm>();

            var elapsed = active is null ? 0 : (int)Math.Max(0, (DateTimeOffset.Now - active.StartedAt).TotalSeconds);
            var status = _isBusy && !string.IsNullOrWhiteSpace(_busyText)
                ? _busyText!
                : active is not null
                    ? $"录制中 · {active.Session.Info.Model ?? active.Session.Serial} (tid={active.TransportId})"
                    : devices.Count > 0
                        ? $"已就绪 · {devices.Count} 台设备在线"
                        : "未发现设备 · 请连接 USB 或点击无线连接";

            return new UiSnapshot(
                devices,
                selected,
                active is not null,
                elapsed,
                active?.Bytes ?? 0,
                active?.AnomalyCount ?? 0,
                markers.Length,
                markers,
                _lastScreenshot,
                totalLogs,
                logs,
                jobs,
                _isBusy,
                _busyText,
                _noticeText,
                _noticeIsError,
                status);
        }
    }

    public IReadOnlyList<LogRow> FilterLogs(string level, string keyword)
    {
        lock (_gate)
        {
            if (_selectedTid is not { } tid || !_deviceLogs.TryGetValue(tid, out var list) || list.Count == 0)
                return Array.Empty<LogRow>();

            IEnumerable<LogRow> q = list;
            if (!string.IsNullOrEmpty(level) && level != "ALL")
                q = q.Where(r => r.Level.Equals(level, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(keyword))
                q = q.Where(r => r.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                                 || r.Tag.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            return q.TakeLast(SnapshotLogCap).ToArray();
        }
    }

    // ---------------- 设备扫描与采集 ----------------

    public async Task RefreshDevicesAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_isBusy)
                return;
            _isBusy = true;
            _busyText = "正在扫描 ADB 设备…";
        }

        try
        {
            await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
            var devices = await _adb.GetDevicesAsync(ct).ConfigureAwait(false);
            await _devices.ApplySnapshotAsync(devices, ct).ConfigureAwait(false);
            EnsureManagerRunning();
            ResolveSelected();
            var onlineCount = _devices.GetPhysicalDevices().Count;
            SetNotice(onlineCount > 0
                ? $"设备列表已刷新：当前 {onlineCount} 台物理设备在线。"
                : "已刷新设备列表，暂未发现已授权的 Android 设备。");
        }
        catch (Exception ex)
        {
            SetNotice($"扫描设备失败：{ex.Message}", isError: true);
        }
        finally
        {
            lock (_gate)
            {
                _isBusy = false;
                _busyText = null;
            }
        }
    }

    public async Task StartCaptureAsync(CapturePreset preset, CancellationToken ct = default)
    {
        var tid = ResolveSelected();
        if (tid is null)
        {
            SetNotice("请先连接并选中一台设备再开始抓取。", isError: true);
            return;
        }

        lock (_gate)
        {
            if (_isBusy || _captures.ContainsKey(tid.Value))
                return;
            _isBusy = true;
            _busyText = "正在探测设备能力并启动采集…";
        }

        try
        {
            var session = _devices.Sessions.FirstOrDefault(s => s.TransportId == tid.Value);
            if (session is null)
            {
                SetNotice("所选设备链路已离线，请重新选择设备。", isError: true);
                return;
            }

            var name = Sanitize(session.Info.SerialNo);
            var workDir = Path.Combine(_workRoot, $"capture_{name}_{DateTime.Now:HHmmss}");
            var cap = await _coordinator.StartAsync(session, preset, workDir, session.Token, ct).ConfigureAwait(false);
            lock (_gate)
            {
                _captures[tid.Value] = cap;
                _captureMode[tid.Value] = cap.Caps.Mode;
                if (_deviceLogs.TryGetValue(tid.Value, out var existing))
                    existing.Clear();
                else
                    _deviceLogs[tid.Value] = new List<LogRow>(256);
            }
            SetNotice($"已启动抓取（{cap.Caps.Mode} 模式 · tid={tid.Value}）。");
        }
        catch (Exception ex)
        {
            SetNotice($"启动抓取失败：{ex.Message}", isError: true);
        }
        finally
        {
            lock (_gate)
            {
                _isBusy = false;
                _busyText = null;
            }
        }
    }

    public async Task<ExportVm?> StopCaptureAsync(CancellationToken ct = default)
    {
        ActiveCapture? cap;
        var tid = ResolveSelected();
        lock (_gate)
        {
            if (_isBusy)
                return null;
            if (tid is null || !_captures.TryGetValue(tid.Value, out cap))
                return _lastExport;
            _captures.Remove(tid.Value);
            _isBusy = true;
            _busyText = "正在停止采集并打包诊断 ZIP…";
        }

        try
        {
            var export = await _coordinator.StopAsync(cap, RedactEnabled, ct).ConfigureAwait(false);
            lock (_gate) _lastExport = export;
            SetNotice($"诊断包已生成：{Path.GetFileName(export.ZipPath)}（{CaptureFormat.Bytes(export.ZipSizeBytes)}）");
            return export;
        }
        catch (Exception ex)
        {
            SetNotice($"停止或打包失败：{ex.Message}", isError: true);
            return null;
        }
        finally
        {
            lock (_gate)
            {
                _isBusy = false;
                _busyText = null;
            }
        }
    }

    // ---------------- 截屏 / 物理按键 / 打点 ----------------

    public async Task<string?> CaptureScreenshotAsync(CancellationToken ct = default)
    {
        var tid = ResolveSelected();
        if (tid is null)
        {
            SetNotice("请先连接设备后再截屏。", isError: true);
            return null;
        }

        try
        {
            var path = await CaptureScreenshotCoreAsync(tid.Value, ct).ConfigureAwait(false);
            SetNotice($"已更新设备截图：{Path.GetFileName(path)}");
            return path;
        }
        catch (Exception ex)
        {
            SetNotice($"截屏失败：{ex.Message}", isError: true);
            return null;
        }
    }

    private async Task<string> CaptureScreenshotCoreAsync(int tid, CancellationToken ct)
    {
        ActiveCapture? cap;
        lock (_gate) _captures.TryGetValue(tid, out cap);

        var dir = cap is not null
            ? Path.Combine(cap.WorkDir, "media", "screenshots")
            : Path.Combine(_workRoot, "media", "screenshots");
        Directory.CreateDirectory(dir);

        var stream = await _adb.ExecOutAsync(tid, "screencap -p", ct).ConfigureAwait(false);
        var path = Path.Combine(dir, $"shot_{DateTime.Now:HHmmss_fff}.png");
        await using (stream.ConfigureAwait(false))
        await using (var fs = File.Create(path))
            await stream.CopyToAsync(fs, ct).ConfigureAwait(false);

        lock (_gate) _lastScreenshot = path;
        return path;
    }

    /// <summary>快捷物理键注入（电源/返回/主页/最近任务）。</summary>
    public async Task SendKeyAsync(string action, CancellationToken ct = default)
    {
        var tid = ResolveSelected();
        if (tid is null)
        {
            SetNotice("请先连接设备后再发送按键指令。", isError: true);
            return;
        }

        var code = action switch
        {
            "power" => 26,
            "back" => 4,
            "home" => 3,
            "recents" => 187,
            _ => 0,
        };
        if (code == 0)
            return;

        try
        {
            await _adb.ShellAsync(tid.Value, $"input keyevent {code}", ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SetNotice($"发送按键失败：{ex.Message}", isError: true);
        }
    }

    public async Task<TimelineMarker?> AddMarkerAsync(string label, CancellationToken ct = default)
    {
        ActiveCapture? cap;
        var tid = ResolveSelected();
        lock (_gate)
        {
            cap = tid is { } t && _captures.TryGetValue(t, out var a) ? a : null;
        }
        if (cap is null)
        {
            SetNotice("请先开始抓取，再按 F9 打点记录复现时刻。", isError: true);
            return null;
        }

        string? shot = null;
        try
        {
            shot = await CaptureScreenshotCoreAsync(cap.TransportId, ct).ConfigureAwait(false);
        }
        catch
        {
            // 截屏失败不影响记录时间轴打点
        }

        var elapsed = (long)Math.Max(0, (DateTimeOffset.Now - cap.StartedAt).TotalMilliseconds);
        var marker = cap.Markers.Mark(string.IsNullOrWhiteSpace(label) ? "复现打点" : label, elapsed, shot);
        SetNotice($"已在 {CaptureFormat.Elapsed((int)(elapsed / 1000))} 打点" + (shot is not null ? "并截屏" : ""));
        return marker;
    }

    // ---------------- 无线操作 ----------------

    public Task<AdbConnectResult> ConnectWirelessAsync(string host, int port, CancellationToken ct = default)
        => _adb.ConnectAsync(host, port, ct);

    public Task<AdbConnectResult> DisconnectWirelessAsync(string host, int port, CancellationToken ct = default)
        => _adb.DisconnectAsync(host, port, ct);

    public Task<AdbPairResult> PairAsync(string host, int port, string code, CancellationToken ct = default)
        => _adb.PairAsync(host, port, code, ct);

    public Task<IReadOnlyList<MdnsService>> ListMdnsAsync(CancellationToken ct = default)
        => _adb.ListMdnsServicesAsync(ct);

    public async Task<AdbConnectResult?> EnableTcpIpAsync(int port = 5555, CancellationToken ct = default)
    {
        var tid = ResolveSelected();
        if (tid is null)
            return null;
        var r = await _adb.EnableTcpIpAsync(tid.Value, port, ct).ConfigureAwait(false);
        if (r.IsSuccess && await _adb.GetDeviceIpAsync(tid.Value, ct).ConfigureAwait(false) is { } ip)
        {
            try { await _adb.ConnectAsync(ip, port, ct).ConfigureAwait(false); } catch { }
        }
        return r;
    }

    private static string Sanitize(string s)
    {
        var chars = new string(s.Where(char.IsLetterOrDigit).Take(16).ToArray());
        return chars.Length == 0 ? "dev" : chars;
    }

    public async ValueTask DisposeAsync()
    {
        try { _tailCts?.Cancel(); } catch { }
        try { if (_tailTask is not null) await _tailTask.ConfigureAwait(false); } catch { }
        _tailCts?.Dispose();

        try { _managerCts?.Cancel(); } catch { }
        try { if (_managerTask is not null) await _managerTask.ConfigureAwait(false); } catch { }
        _managerCts?.Dispose();

        ActiveCapture[] caps;
        lock (_gate) { caps = _captures.Values.ToArray(); _captures.Clear(); }
        foreach (var cap in caps)
        {
            try { cap.Cts.Cancel(); } catch { }
            try { await cap.RunTask.ConfigureAwait(false); } catch { }
        }
        await _devices.DisposeAsync().ConfigureAwait(false);
    }
}
