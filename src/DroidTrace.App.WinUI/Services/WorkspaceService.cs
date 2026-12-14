using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;

namespace DroidTrace.App.WinUI.Services;

/// <summary>
/// 工作区服务：在 MVU 之外托管 <see cref="AdbClient"/>、<see cref="DeviceSessionManager"/> 与多设备独立采集。
/// UI 只通过 <see cref="Snapshot"/> 拉取轻量快照（由节流定时器驱动），绝不把高频日志/帧塞进 Reactor State。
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
    private readonly List<LogRow> _logs = new();
    private readonly AnomalyWatcher _anomaly = new();
    private long _seq;
    private int? _selectedTid;
    private string? _lastScreenshot;
    private ExportVm? _lastExport;
    private CancellationTokenSource? _managerCts;
    private Task? _managerTask;

    private const int RingCapacity = 5000;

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
        try
        {
            await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
            var initial = await _adb.GetDevicesAsync(ct).ConfigureAwait(false);
            await _devices.ApplySnapshotAsync(initial, ct).ConfigureAwait(false);
            _managerCts = new CancellationTokenSource();
            _managerTask = _devices.RunAsync(_managerCts.Token);
        }
        catch
        {
            // 无 adb server 时保持空态
        }
    }

    // ---------------- 选择 ----------------

    public void SelectDevice(int transportId)
    {
        lock (_gate) _selectedTid = transportId;
    }

    public void SelectLink(int transportId) => SelectDevice(transportId);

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
            return null;
        }
    }

    // ---------------- 轮询（UI 节流驱动） ----------------

    /// <summary>由 UI 定时器调用：尾随日志、更新异常/字节。</summary>
    public void Poll()
    {
        ResolveSelected();
        ActiveCapture[] caps;
        lock (_gate) caps = _captures.Values.ToArray();
        foreach (var cap in caps)
            Tail(cap);
    }

    private void Tail(ActiveCapture cap)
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
            while (sr.ReadLine() is { } line)
                AddLogLine(line, cap);
            cap.LogOffset = fs.Length;
            cap.Bytes = fs.Length;
        }
        catch
        {
            // 文件正在写入，下次再读
        }
    }

    private void AddLogLine(string line, ActiveCapture cap)
    {
        if (string.IsNullOrEmpty(line))
            return;
        foreach (var _ in _anomaly.Scan(line))
            cap.AnomalyCount++;

        var entry = LogcatParser.ParseThreadTime(line);
        var row = entry is null
            ? new LogRow(Interlocked.Increment(ref _seq), DateTime.Now.ToString("HH:mm:ss.fff"), "?", "", line)
            : new LogRow(Interlocked.Increment(ref _seq), entry.Timestamp.ToString("HH:mm:ss.fff"),
                entry.Level, entry.Tag, entry.Message);

        lock (_gate)
        {
            _logs.Add(row);
            if (_logs.Count > RingCapacity)
                _logs.RemoveRange(0, _logs.Count - RingCapacity);
        }
    }

    // ---------------- 快照 ----------------

    public UiSnapshot Snapshot()
    {
        lock (_gate)
        {
            var selected = _selectedTid;
            var phys = _devices.GetPhysicalDevices();
            var devices = new List<DeviceVm>(phys.Count);
            foreach (var p in phys)
            {
                var links = p.Links
                    .Select(l => new DeviceLinkVm(l.TransportId, l.TransportType, l.TransportId == (selected ?? -1)))
                    .ToArray();
                var selLink = p.Links.FirstOrDefault(l => l.TransportId == selected) ?? p.Preferred;
                var recording = p.Links.Any(l => _captures.ContainsKey(l.TransportId));
                var mode = p.Links.Any(l => _captureMode.TryGetValue(l.TransportId, out var m) && m == CaptureMode.Root)
                    ? "ROOT" : "ADB";
                devices.Add(new DeviceVm(
                    p.SerialNo,
                    p.Preferred.Info.Model ?? "—",
                    p.Preferred.Info.AndroidVersion ?? "—",
                    mode,
                    selLink.TransportType,
                    links,
                    recording,
                    selLink.TransportId == selected));
            }

            ActiveCapture? active = selected is { } st && _captures.TryGetValue(st, out var a) ? a : null;
            var logs = _logs.Count <= 3000 ? _logs.ToArray() : _logs.GetRange(_logs.Count - 3000, 3000).ToArray();
            var jobs = active?.Runner.Results
                .OrderBy(r => r.JobId)
                .Select(r => new JobVm(r.JobId, r.Status.ToString(), r.BytesWritten, r.DurationMs, r.ErrorMessage))
                .ToArray() ?? Array.Empty<JobVm>();

            var elapsed = active is null ? 0 : (int)Math.Max(0, (DateTimeOffset.Now - active.StartedAt).TotalSeconds);
            var status = active is not null
                ? $"录制中 · tid={active.TransportId}"
                : devices.Count > 0 ? "就绪" : "未发现设备（检查 USB / 无线调试）";

            return new UiSnapshot(
                devices,
                active is not null,
                elapsed,
                active?.Bytes ?? 0,
                active?.AnomalyCount ?? 0,
                active?.Markers.Snapshot().Count ?? 0,
                _lastScreenshot,
                logs,
                jobs,
                status);
        }
    }

    public IReadOnlyList<LogRow> FilterLogs(string level, string keyword)
    {
        lock (_gate)
        {
            IEnumerable<LogRow> q = _logs;
            if (!string.IsNullOrEmpty(level) && level != "ALL")
                q = q.Where(r => r.Level.Equals(level, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(keyword))
                q = q.Where(r => r.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                                 || r.Tag.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            return q.TakeLast(3000).ToArray();
        }
    }

    // ---------------- 采集 ----------------

    public async Task StartCaptureAsync(CapturePreset preset, CancellationToken ct = default)
    {
        var tid = ResolveSelected();
        if (tid is null)
            return;
        lock (_gate) { if (_captures.ContainsKey(tid.Value)) return; }

        var session = _devices.Sessions.FirstOrDefault(s => s.TransportId == tid.Value);
        if (session is null)
            return;

        var name = Sanitize(session.Info.SerialNo);
        var workDir = Path.Combine(_workRoot, $"capture_{name}_{DateTime.Now:HHmmss}");
        var cap = await _coordinator.StartAsync(session, preset, workDir, session.Token, ct).ConfigureAwait(false);
        lock (_gate)
        {
            _captures[tid.Value] = cap;
            _captureMode[tid.Value] = cap.Caps.Mode;
        }
    }

    public async Task<ExportVm?> StopCaptureAsync(CancellationToken ct = default)
    {
        ActiveCapture? cap;
        var tid = ResolveSelected();
        lock (_gate)
        {
            if (tid is null || !_captures.TryGetValue(tid.Value, out cap))
                return _lastExport;
            _captures.Remove(tid.Value);
        }

        var export = await _coordinator.StopAsync(cap, RedactEnabled, ct).ConfigureAwait(false);
        lock (_gate) _lastExport = export;
        return export;
    }

    // ---------------- 截屏 / 打点 ----------------

    public async Task<string?> CaptureScreenshotAsync(CancellationToken ct = default)
    {
        int? tid;
        lock (_gate) tid = _selectedTid;
        if (tid is null)
            return null;
        try
        {
            var stream = await _adb.ExecOutAsync(tid.Value, "screencap -p", ct).ConfigureAwait(false);
            var dir = Path.Combine(_workRoot, "media", "screenshots");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"shot_{DateTime.Now:HHmmss_fff}.png");
            await using (stream.ConfigureAwait(false))
            await using (var fs = File.Create(path))
                await stream.CopyToAsync(fs, ct).ConfigureAwait(false);
            lock (_gate) _lastScreenshot = path;
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>快捷物理键注入（电源/返回/主页/最近任务）。</summary>
    public async Task SendKeyAsync(string action, CancellationToken ct = default)
    {
        int? tid;
        lock (_gate) tid = _selectedTid;
        if (tid is null)
            return;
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
        try { await _adb.ShellAsync(tid.Value, $"input keyevent {code}", ct).ConfigureAwait(false); } catch { }
    }

    public async Task<TimelineMarker?> AddMarkerAsync(string label, CancellationToken ct = default)
    {
        ActiveCapture? cap;
        lock (_gate)
        {
            var tid = _selectedTid;
            cap = tid is { } t && _captures.TryGetValue(t, out var a) ? a : null;
        }
        if (cap is null)
            return null;

        var shot = await CaptureScreenshotAsync(ct).ConfigureAwait(false);
        var elapsed = (long)(DateTimeOffset.Now - cap.StartedAt).TotalMilliseconds;
        return cap.Markers.Mark(string.IsNullOrWhiteSpace(label) ? "打点" : label, elapsed, shot);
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
        int? tid;
        lock (_gate) tid = _selectedTid;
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
        try { _managerCts?.Cancel(); } catch { }
        try { if (_managerTask is not null) await _managerTask.ConfigureAwait(false); } catch { }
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
