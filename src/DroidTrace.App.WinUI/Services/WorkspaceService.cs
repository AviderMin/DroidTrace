using DroidTrace.App.WinUI.State;
using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace DroidTrace.App.WinUI.Services;

/// <summary>
/// 工作区服务：在 MVU 之外托管 <see cref="AdbClient"/>、<see cref="DeviceSessionManager"/> 与多设备独立采集。
/// 实时 Logcat 在设备上线后立即启动并与抓包录制解耦；抓包任务独立落盘并实时汇总字节数。
/// </summary>
public sealed class WorkspaceService : IAsyncDisposable
{
    private sealed record DeviceExtraInfo(string Manufacturer, string Sdk, string BuildId, string DeviceCode);

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly AdbClient _adb = new();
    private readonly DeviceSessionManager _devices;
    private readonly CaptureCoordinator _coordinator;
    private readonly string _workRoot;
    private readonly CancellationTokenSource _serviceCts = new();
    private readonly EventHandler _processExitHandler;

    private readonly object _gate = new();
    private readonly Dictionary<int, ActiveCapture> _captures = new();
    private readonly Dictionary<int, CaptureMode> _captureMode = new();
    private readonly Dictionary<int, RootProbeResult> _rootStates = new();
    private readonly Dictionary<int, DeviceExtraInfo> _deviceExtras = new();
    private readonly HashSet<int> _probedOnlineTids = new();
    private readonly Dictionary<int, Task> _liveLogTasks = new();
    private readonly Dictionary<int, List<LogRow>> _deviceLogs = new();
    private readonly Dictionary<int, Task> _livePerfTasks = new();
    private readonly Dictionary<int, CancellationTokenSource> _livePerfCts = new();
    private readonly Dictionary<int, bool> _livePerfUsingRoot = new();
    private readonly Dictionary<int, List<PerfSample>> _devicePerf = new();
    private long _seq;
    private long _perfSeq;
    private long _stateVersion;
    private long _logVersion;
    private long _perfVersion;
    private long _mirrorVersion;
    private BitmapImage? _liveFrame;
    private int _liveWidth;
    private int _liveHeight;
    private readonly Dictionary<int, CancellationTokenSource> _liveMirrorCts = new();
    private readonly Dictionary<int, Task> _liveMirrorTasks = new();
    private readonly DispatcherQueue? _dispatcher;
    private int? _selectedTid;
    private string? _lastScreenshot;
    private bool _screenshotLoading;
    private string? _screenshotError;
    private ExportVm? _lastExport;
    private bool _isBusy;
    private string? _busyText;
    private readonly List<ToastItem> _toasts = new();
    private long _toastSeq;

    private CancellationTokenSource? _managerCts;
    private Task? _managerTask;

    private const int RingCapacity = 5000;
    private const int SnapshotLogCap = 3000;
    private const int PerfRingCapacity = 600;
    private const int MaxVisibleToasts = 3;

    public WorkspaceService()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        Settings = AppSettings.Load();
        Preset = Settings.DefaultPreset;
        RedactEnabled = Settings.DefaultRedact;

        _workRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DroidTrace");
        Directory.CreateDirectory(_workRoot);
        Directory.CreateDirectory(Settings.ExportDirectory);

        _coordinator = new CaptureCoordinator(_adb);
        _devices = new DeviceSessionManager(
            ct => _adb.TrackDevicesAsync(ct),
            DeviceSessionManager.CreateAdbProbe(_adb),
            _workRoot);
        _devices.DeviceOnline += OnDeviceOnline;
        _devices.DeviceOffline += OnDeviceOffline;

        _processExitHandler = (_, _) =>
        {
            try { DisposeAsync().AsTask().Wait(3000); } catch { }
        };
        AppDomain.CurrentDomain.ProcessExit += _processExitHandler;
    }

    public string WorkRoot => _workRoot;
    public AppSettingsData Settings { get; private set; }
    public CapturePreset Preset { get; set; }
    public bool RedactEnabled { get; set; }
    public long StateVersion => Volatile.Read(ref _stateVersion);
    public long LogVersion => Volatile.Read(ref _logVersion);
    public long PerfVersion => Volatile.Read(ref _perfVersion);

    private void BumpState() => Interlocked.Increment(ref _stateVersion);
    private void BumpLogs() => Interlocked.Increment(ref _logVersion);
    private void BumpPerf() => Interlocked.Increment(ref _perfVersion);

    public void UpdateSettings(AppSettingsData next)
    {
        var saved = AppSettings.Save(next);
        lock (_gate)
        {
            Settings = saved;
            Preset = saved.DefaultPreset;
            RedactEnabled = saved.DefaultRedact;
        }
        SetNotice("设置已保存并立即生效。");
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        try
        {
            await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
            var initial = await _adb.GetDevicesAsync(ct).ConfigureAwait(false);
            await _devices.ApplySnapshotAsync(initial, ct).ConfigureAwait(false);
            EnsureManagerRunning();
            ResolveSelected();
            TriggerOnlineProbesForExistingSessions();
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

    // ---------------- 设备上线自动任务（实时 Logcat + 机型详情 + su + 首帧截图） ----------------

    private void TriggerOnlineProbesForExistingSessions()
    {
        foreach (var session in _devices.Sessions)
            OnDeviceOnline(session);
    }

    private void OnDeviceOnline(DeviceSessionContext session)
    {
        StartLiveLogcat(session);
        StartLiveMirror(session);

        lock (_gate)
        {
            if (!_probedOnlineTids.Add(session.TransportId))
                return;
        }
        // 设备作用域清理钩子：拔线/退出时统一取消并收敛该设备的实时日志、性能采样与采集任务。
        var tid = session.TransportId;
        session.AddCleanup(_ => CleanupDeviceResourcesAsync(tid));
        _ = HandleSessionOnlineAsync(session);
    }

    private void OnDeviceOffline(DeviceSessionContext session)
    {
        CancellationTokenSource? perfCts = null;
        CancellationTokenSource? mirrorCts = null;
        ActiveCapture? cap = null;
        lock (_gate)
        {
            _probedOnlineTids.Remove(session.TransportId);
            _rootStates.Remove(session.TransportId);
            _deviceExtras.Remove(session.TransportId);
            _captureMode.Remove(session.TransportId);
            _livePerfUsingRoot.Remove(session.TransportId);
            if (_livePerfCts.Remove(session.TransportId, out var c))
                perfCts = c;
            if (_liveMirrorCts.Remove(session.TransportId, out var mc))
                mirrorCts = mc;
            // 设备离线即取消并移除残留采集与日志/性能缓存，避免僵尸任务与无界内存增长（此处不打包）
            if (_captures.Remove(session.TransportId, out var removedCap))
                cap = removedCap;
            _deviceLogs.Remove(session.TransportId);
            _devicePerf.Remove(session.TransportId);
        }
        try { perfCts?.Cancel(); } catch { }
        try { perfCts?.Dispose(); } catch { }
        try { mirrorCts?.Cancel(); } catch { }
        try { cap?.Cts.Cancel(); } catch { }
        BumpState();
        BumpPerf();
    }

    /// <summary>会话销毁时（拔线/退出）取消并等待该设备的实时日志、性能采样与采集任务收敛。</summary>
    private async Task CleanupDeviceResourcesAsync(int tid)
    {
        CancellationTokenSource? perfCts, mirrorCts;
        ActiveCapture? cap;
        Task? logTask, perfTask, mirrorTask;
        lock (_gate)
        {
            _livePerfCts.TryGetValue(tid, out perfCts);
            _liveMirrorCts.TryGetValue(tid, out mirrorCts);
            _captures.TryGetValue(tid, out cap);
            _liveLogTasks.TryGetValue(tid, out logTask);
            _livePerfTasks.TryGetValue(tid, out perfTask);
            _liveMirrorTasks.TryGetValue(tid, out mirrorTask);
        }

        try { perfCts?.Cancel(); } catch { }
        try { mirrorCts?.Cancel(); } catch { }
        try { cap?.Cts.Cancel(); } catch { }

        var waits = new List<Task>(4);
        if (logTask is not null) waits.Add(logTask);
        if (perfTask is not null) waits.Add(perfTask);
        if (mirrorTask is not null) waits.Add(mirrorTask);
        if (cap is not null) waits.Add(cap.RunTask);
        if (waits.Count > 0)
        {
            try { await Task.WhenAny(Task.WhenAll(waits), Task.Delay(2000)).ConfigureAwait(false); }
            catch { /* 清理尽力而为 */ }
        }
    }

    private void StartLiveLogcat(DeviceSessionContext session)
    {
        var tid = session.TransportId;
        lock (_gate)
        {
            if (_liveLogTasks.TryGetValue(tid, out var existing) && !existing.IsCompleted)
                return;
            _liveLogTasks[tid] = Task.Run(() => RunLiveLogcatAsync(session));
        }
    }

    private async Task RunLiveLogcatAsync(DeviceSessionContext session)
    {
        var tid = session.TransportId;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(session.Token, _serviceCts.Token);
        var ct = linked.Token;
        var useTailArg = true;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long linesRead = 0;
                var cmd = useTailArg ? "logcat -v threadtime -T 100" : "logcat -v threadtime";
                try
                {
                    var stream = await _adb.ExecOutAsync(tid, cmd, ct).ConfigureAwait(false);
                    await using (stream.ConfigureAwait(false))
                    await using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
                    using (var sr = new StreamReader(stream))
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            var line = await sr.ReadLineAsync(ct).ConfigureAwait(false);
                            if (line is null)
                                break;
                            linesRead++;
                            ProcessLiveLogLine(tid, line);
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    if (useTailArg && linesRead == 0)
                    {
                        useTailArg = false;
                        continue;
                    }
                }

                if (useTailArg && linesRead == 0)
                {
                    useTailArg = false;
                    continue;
                }

                if (!ct.IsCancellationRequested)
                    await Task.Delay(1500, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 设备下线或应用退出
        }
        finally
        {
            lock (_gate) _liveLogTasks.Remove(tid);
        }
    }

    private void StartLiveMirror(DeviceSessionContext session)
    {
        var tid = session.TransportId;
        lock (_gate)
        {
            if (_liveMirrorTasks.TryGetValue(tid, out var existing) && !existing.IsCompleted)
                return;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(session.Token, _serviceCts.Token);
            _liveMirrorCts[tid] = cts;
            _liveMirrorTasks[tid] = Task.Run(() => RunLiveMirrorAsync(session, cts));
        }
    }

    private async Task RunLiveMirrorAsync(DeviceSessionContext session, CancellationTokenSource cts)
    {
        var tid = session.TransportId;
        var ct = cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int? selected;
                lock (_gate) selected = _selectedTid;
                if (selected != tid)
                {
                    await Task.Delay(400, ct).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    var png = await ReadFrameAsync(tid, ct).ConfigureAwait(false);
                    var (frame, w, h) = await DecodeFrameAsync(png, ct).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _liveFrame = frame;
                        _liveWidth = w;
                        _liveHeight = h;
                        _mirrorVersion++;
                    }
                    BumpState();
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // 单帧失败忽略，下一帧重试
                }

                await Task.Delay(200, ct).ConfigureAwait(false); // ~5 fps
            }
        }
        catch (OperationCanceledException)
        {
            // 设备下线或应用退出
        }
        finally
        {
            lock (_gate)
            {
                _liveMirrorCts.Remove(tid);
                _liveMirrorTasks.Remove(tid);
            }
            try { cts.Dispose(); } catch { }
        }
    }

    private async Task<byte[]> ReadFrameAsync(int tid, CancellationToken ct)
    {
        var stream = await _adb.ExecOutAsync(tid, "screencap -p", ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        using (var ms = new MemoryStream())
        {
            await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
        }
    }

    private Task<(BitmapImage Frame, int Width, int Height)> DecodeFrameAsync(byte[] png, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<(BitmapImage, int, int)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dq = _dispatcher;
        if (dq is null)
        {
            tcs.SetException(new InvalidOperationException("缺少 UI DispatcherQueue，无法渲染实时画面。"));
            return tcs.Task;
        }

        if (!dq.TryEnqueue(async () =>
        {
            try
            {
                var bmp = new BitmapImage();
                var ms = new InMemoryRandomAccessStream();
                var writer = new DataWriter(ms.GetOutputStreamAt(0));
                writer.WriteBytes(png);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
                writer.Dispose();
                ms.Seek(0);
                await bmp.SetSourceAsync(ms);
                tcs.TrySetResult((bmp, (int)bmp.PixelWidth, (int)bmp.PixelHeight));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetException(new InvalidOperationException("无法调度 UI 线程。"));
        }
        return tcs.Task;
    }

    /// <summary>鼠标点按：把 0..1 归一化坐标换算成设备像素并注入 tap。</summary>
    public void TapNormalized(double nx, double ny)
    {
        lock (_gate)
        {
            if (_selectedTid is not { } tid) return;
            if (ToPixel(nx, ny, _liveWidth, _liveHeight) is not { } p) return;
            _ = Task.Run(async () =>
            {
                try { await _adb.TapAsync(tid, p.X, p.Y, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { SetNotice($"触控失败：{ex.Message}", isError: true); }
            });
        }
    }

    /// <summary>鼠标滑动：起止归一化坐标换算为设备像素并注入 swipe。</summary>
    public void SwipeNormalized(double x1, double y1, double x2, double y2, int durationMs)
    {
        lock (_gate)
        {
            if (_selectedTid is not { } tid) return;
            var a = ToPixel(x1, y1, _liveWidth, _liveHeight);
            var b = ToPixel(x2, y2, _liveWidth, _liveHeight);
            if (a is not { } p1 || b is not { } p2) return;
            _ = Task.Run(async () =>
            {
                try { await _adb.SwipeAsync(tid, p1.X, p1.Y, p2.X, p2.Y, durationMs, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { SetNotice($"滑动失败：{ex.Message}", isError: true); }
            });
        }
    }

    private static (int X, int Y)? ToPixel(double nx, double ny, int width, int height)
    {
        if (width <= 0 || height <= 0)
            return null;
        var x = (int)Math.Clamp(nx * width, 0, width - 1);
        var y = (int)Math.Clamp(ny * height, 0, height - 1);
        return (x, y);
    }

    private void ProcessLiveLogLine(int tid, string line)
    {
        if (string.IsNullOrEmpty(line))
            return;

        var entry = LogcatParser.ParseThreadTime(line);
        var row = entry is null
            ? new LogRow(Interlocked.Increment(ref _seq), DateTime.Now.ToString("HH:mm:ss.fff"), "?", "", line)
            : new LogRow(Interlocked.Increment(ref _seq), entry.Timestamp.ToString("HH:mm:ss.fff"),
                entry.Level, entry.Tag, entry.Message);

        ActiveCapture? active;
        lock (_gate)
        {
            if (!_deviceLogs.TryGetValue(tid, out var list))
            {
                list = new List<LogRow>(256);
                _deviceLogs[tid] = list;
            }
            list.Add(row);
            if (list.Count > RingCapacity)
                list.RemoveRange(0, list.Count - RingCapacity);

            _captures.TryGetValue(tid, out active);
        }

        BumpLogs();

        if (active is not null)
        {
            var hits = active.Anomaly.Scan(line);
            if (hits.Count > 0)
            {
                active.AddAnomalies(hits.Count);
                BumpState();
            }
        }
    }

    private async Task HandleSessionOnlineAsync(DeviceSessionContext session)
    {
        var tid = session.TransportId;
        var ct = session.Token;

        // 1. 采集机型补充信息（供点击型号一键复制）
        try
        {
            var raw = await _adb.ShellAsync(
                tid,
                "getprop ro.product.manufacturer; echo __DTSEP__; getprop ro.build.version.sdk; echo __DTSEP__; getprop ro.build.display.id; echo __DTSEP__; getprop ro.product.device",
                ct).ConfigureAwait(false);
            var parts = raw.Split(["__DTSEP__"], StringSplitOptions.None);
            if (parts.Length >= 4)
            {
                var extra = new DeviceExtraInfo(
                    CleanProp(parts[0]),
                    CleanProp(parts[1]),
                    CleanProp(parts[2]),
                    CleanProp(parts[3]));
                lock (_gate) _deviceExtras[tid] = extra;
                BumpState();
            }
        }
        catch
        {
            // 非关键属性，允许退回基础信息
        }

        // 2. 自动尝试 su 探测 ROOT 状态
        if (Settings.AutoProbeRootOnConnect && !ct.IsCancellationRequested)
        {
            try
            {
                await ProbeRootForDeviceAsync(tid, notifyOnResult: false, ct).ConfigureAwait(false);
            }
            catch
            {
                // 忽略设备离线取消
            }
        }

        // 2.5 启动实时 FPS / CPU / GPU / DDR 性能采样流（优先使用已获批的 ROOT 权限）
        if (!ct.IsCancellationRequested)
        {
            bool useRoot;
            lock (_gate)
                useRoot = _rootStates.TryGetValue(tid, out var rs) && rs.Status == RootProbeStatus.Granted;
            StartLivePerfMonitor(session, useRoot);
        }

        // 3. 首次连接自动截取一帧设备画面
        if (Settings.AutoScreenshotOnConnect && !ct.IsCancellationRequested)
        {
            var shouldShot = false;
            lock (_gate)
            {
                var selected = _selectedTid ?? tid;
                shouldShot = selected == tid && string.IsNullOrEmpty(_lastScreenshot);
            }
            if (shouldShot)
            {
                try
                {
                    await CaptureScreenshotCoreAsync(tid, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lock (_gate) _screenshotError = ex.Message;
                }
            }
        }
    }

    public async Task<RootProbeResult> ProbeRootForDeviceAsync(int transportId, bool notifyOnResult = true, CancellationToken ct = default)
    {
        lock (_gate)
            _rootStates[transportId] = new RootProbeResult(RootProbeStatus.Probing, "正在执行 id -u / su 探测…");
        BumpState();

        var res = await CapabilityProbe.ProbeRootAsync(_adb, transportId, null, ct).ConfigureAwait(false);
        lock (_gate)
        {
            _rootStates[transportId] = res;
            _captureMode[transportId] = res.Status == RootProbeStatus.Granted ? CaptureMode.Root : CaptureMode.Adb;
        }
        BumpState();

        if (res.Status == RootProbeStatus.Granted)
        {
            DeviceSessionContext? upgradeSession = null;
            lock (_gate)
            {
                if (!(_livePerfUsingRoot.TryGetValue(transportId, out var activeRoot) && activeRoot))
                    upgradeSession = _devices.Sessions.FirstOrDefault(s => s.TransportId == transportId);
            }
            if (upgradeSession is not null)
                StartLivePerfMonitor(upgradeSession, useRoot: true);

            if (notifyOnResult)
                SetNotice("已成功获取 ROOT (uid=0) 权限，抓取与性能监控已启用内核级能力。");
        }
        else
        {
            SetNotice(
                notifyOnResult
                    ? $"ROOT 授权失败：{res.Detail}"
                    : "su 权限未授予：请点击设备卡片上的灰色「ROOT 未授权」查看 Magisk / KernelSU 授权方法。",
                isError: notifyOnResult);
        }
        return res;
    }

    private static string CleanProp(string s)
    {
        var t = s.Trim();
        return string.IsNullOrWhiteSpace(t) ? "—" : t;
    }

    // ---------------- 选择与状态提示 ----------------

    public void SelectDevice(int transportId)
    {
        lock (_gate)
        {
            if (_selectedTid == transportId)
                return;
            _selectedTid = transportId;
            // 切换设备时清空截图相关字段，避免显示上一台设备的画面或错误
            _lastScreenshot = null;
            _screenshotLoading = false;
            _screenshotError = null;
        }
        BumpState();
    }

    public void SelectLink(int transportId) => SelectDevice(transportId);

    public void SetNotice(string text, bool isError = false)
    {
        ShowToast(text, isError ? ToastKind.Error : InferToastKind(text));
    }

    public void ShowToast(string text, ToastKind kind = ToastKind.Info, string? title = null, TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var cleanText = text.Trim();
        var resolvedTitle = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : kind switch
            {
                ToastKind.Success => "已完成",
                ToastKind.Warning => "注意",
                ToastKind.Error => "操作提示",
                _ => "状态",
            };
        var lifetime = duration ?? kind switch
        {
            ToastKind.Error => TimeSpan.FromMilliseconds(5500),
            ToastKind.Warning => TimeSpan.FromMilliseconds(4500),
            _ => TimeSpan.FromMilliseconds(3200),
        };
        var expiresAt = DateTimeOffset.UtcNow + lifetime;

        lock (_gate)
        {
            // 同文案去重：刷新时间并移至顶部，避免快速连点导致刷屏
            _toasts.RemoveAll(t => string.Equals(t.Message, cleanText, StringComparison.Ordinal) && t.Kind == kind);
            _toasts.Insert(0, new ToastItem(Interlocked.Increment(ref _toastSeq), resolvedTitle, cleanText, kind, expiresAt));
            if (_toasts.Count > MaxVisibleToasts)
                _toasts.RemoveRange(MaxVisibleToasts, _toasts.Count - MaxVisibleToasts);
        }
        BumpState();
    }

    public void DismissToast(long id)
    {
        bool removed;
        lock (_gate)
        {
            removed = _toasts.RemoveAll(t => t.Id == id) > 0;
        }
        if (removed)
            BumpState();
    }

    public void DismissNotice()
    {
        bool hadAny;
        lock (_gate)
        {
            hadAny = _toasts.Count > 0;
            _toasts.Clear();
        }
        if (hadAny)
            BumpState();
    }

    private void PruneExpiredToasts()
    {
        var now = DateTimeOffset.UtcNow;
        bool removed;
        lock (_gate)
        {
            if (_toasts.Count == 0)
                return;
            removed = _toasts.RemoveAll(t => now >= t.ExpiresAt) > 0;
        }
        if (removed)
            BumpState();
    }

    private static ToastKind InferToastKind(string text)
    {
        if (text.Contains("未授予", StringComparison.Ordinal)
            || text.Contains("暂未发现", StringComparison.Ordinal)
            || text.Contains("未扫描到", StringComparison.Ordinal)
            || text.Contains("暂未就绪", StringComparison.Ordinal))
        {
            return ToastKind.Warning;
        }

        if (text.Contains("已成功", StringComparison.Ordinal)
            || text.Contains("已复制", StringComparison.Ordinal)
            || text.Contains("已保存", StringComparison.Ordinal)
            || text.Contains("已生成", StringComparison.Ordinal)
            || text.Contains("已启动", StringComparison.Ordinal)
            || text.Contains("已更新", StringComparison.Ordinal)
            || text.Contains("打点", StringComparison.Ordinal)
            || text.Contains("已选中并复制", StringComparison.Ordinal))
        {
            return ToastKind.Success;
        }

        return ToastKind.Info;
    }

    private int? ResolveSelected()
    {
        int? result;
        bool changed;
        lock (_gate)
        {
            var prev = _selectedTid;
            if (_selectedTid is { } tid && _devices.Sessions.Any(s => s.TransportId == tid))
            {
                result = tid;
                changed = false;
            }
            else
            {
                var first = _devices.GetPhysicalDevices().FirstOrDefault();
                var link = first?.Preferred.TransportId;
                _selectedTid = link;
                result = link;
                changed = prev != _selectedTid;
                if (changed)
                {
                    // 选中设备变化时清空截图状态，避免串台
                    _lastScreenshot = null;
                    _screenshotLoading = false;
                    _screenshotError = null;
                }
            }
        }
        if (changed)
            BumpState();
        return result;
    }

    /// <summary>由 UI 定时器调用：维护选中设备解析并自动清理已到期的悬浮 Toast。</summary>
    public void Poll()
    {
        ResolveSelected();
        PruneExpiredToasts();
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
        BumpLogs();
    }

    private void StartLivePerfMonitor(DeviceSessionContext session, bool useRoot)
    {
        var tid = session.TransportId;
        CancellationTokenSource? prevCts = null;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_livePerfTasks.TryGetValue(tid, out var existing)
                && !existing.IsCompleted
                && _livePerfUsingRoot.TryGetValue(tid, out var prevRoot)
                && prevRoot == useRoot)
            {
                return;
            }

            if (_livePerfCts.Remove(tid, out var old))
                prevCts = old;

            cts = CancellationTokenSource.CreateLinkedTokenSource(session.Token, _serviceCts.Token);
            _livePerfCts[tid] = cts;
            _livePerfUsingRoot[tid] = useRoot;
            _livePerfTasks[tid] = Task.Run(() => RunLivePerfAsync(session, useRoot, cts));
        }

        try { prevCts?.Cancel(); } catch { }
        BumpPerf();
    }

    private async Task RunLivePerfAsync(DeviceSessionContext session, bool useRoot, CancellationTokenSource cts)
    {
        var tid = session.TransportId;
        var ct = cts.Token;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var cmd = PerfSamplerScript.BuildStreamCommand(useRoot, intervalSeconds: 0.2);
                    var stream = await _adb.ExecOutAsync(tid, cmd, ct).ConfigureAwait(false);
                    await using (stream.ConfigureAwait(false))
                    await using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
                    using (var sr = new StreamReader(stream))
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            var line = await sr.ReadLineAsync(ct).ConfigureAwait(false);
                            if (line is null)
                                break;

                            var sample = PerfMetricsParser.ParseLine(line, Interlocked.Increment(ref _perfSeq));
                            if (sample is null)
                                continue;

                            lock (_gate)
                            {
                                if (!_devicePerf.TryGetValue(tid, out var list))
                                {
                                    list = new List<PerfSample>(128);
                                    _devicePerf[tid] = list;
                                }
                                list.Add(sample);
                                if (list.Count > PerfRingCapacity)
                                    list.RemoveRange(0, list.Count - PerfRingCapacity);
                            }
                            BumpPerf();
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // 忽略瞬时断开，稍后重连
                }

                if (!ct.IsCancellationRequested)
                    await Task.Delay(1500, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 设备下线、权限升级切换或服务关闭
        }
        finally
        {
            lock (_gate)
            {
                if (_livePerfCts.TryGetValue(tid, out var cur) && ReferenceEquals(cur, cts))
                {
                    _livePerfCts.Remove(tid);
                    _livePerfTasks.Remove(tid);
                }
            }
            try { cts.Dispose(); } catch { }
        }
    }

    public PerfSnapshotVm GetPerfSnapshot()
    {
        lock (_gate)
        {
            var tid = _selectedTid;
            var usingRoot = tid is { } id && _livePerfUsingRoot.TryGetValue(id, out var ur) && ur;
            if (tid is not { } validTid || !_devicePerf.TryGetValue(validTid, out var list) || list.Count == 0)
                return PerfSnapshotVm.Empty with { UsingRoot = usingRoot };

            var samples = list.ToArray();
            var latest = samples[^1];
            var stats = PerfMetricsCsv.Summarize(samples);
            return new PerfSnapshotVm(latest, stats, samples, usingRoot);
        }
    }

    public void ClearPerfSamples()
    {
        var tid = ResolveSelected();
        if (tid is null)
            return;
        lock (_gate)
        {
            if (_devicePerf.TryGetValue(tid.Value, out var list))
                list.Clear();
        }
        BumpPerf();
    }

    public void PreviewScreenshot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            SetNotice("该打点截图文件不存在或已被清理。", isError: true);
            return;
        }
        lock (_gate)
        {
            _lastScreenshot = path;
            _screenshotError = null;
        }
        BumpState();
    }

    public void ReportScreenshotRenderError(string message)
    {
        lock (_gate) _screenshotError = message;
        BumpState();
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

                var rootRes = _rootStates.TryGetValue(selLink.TransportId, out var rs)
                    ? rs
                    : p.Links.Select(l => _rootStates.TryGetValue(l.TransportId, out var r) ? r : null)
                        .FirstOrDefault(r => r is not null)
                    ?? new RootProbeResult(RootProbeStatus.Unknown, null);

                var mode = rootRes.Status == RootProbeStatus.Granted
                    || p.Links.Any(l => _captureMode.TryGetValue(l.TransportId, out var m) && m == CaptureMode.Root)
                    ? "ROOT" : "ADB";

                var extra = _deviceExtras.TryGetValue(selLink.TransportId, out var ex) ? ex : null;
                var model = p.Preferred.Info.Model ?? "Android 设备";
                var android = p.Preferred.Info.AndroidVersion ?? "—";
                var linkBadge = selLink.TransportType switch
                {
                    AdbTransportType.Usb => "USB",
                    AdbTransportType.WirelessTcpIp => "Wi-Fi",
                    AdbTransportType.WirelessTls => "TLS",
                    _ => "ADB",
                };
                var rootText = rootRes.Status switch
                {
                    RootProbeStatus.Granted => "已授权 (uid=0)",
                    RootProbeStatus.Probing => "检测中",
                    RootProbeStatus.Denied => "未授权",
                    _ => "未知",
                };
                var copySummary =
                    $"机型：{model}" + (extra is not null && extra.Manufacturer != "—" ? $" ({extra.Manufacturer})" : "") + "\n" +
                    $"代号：{extra?.DeviceCode ?? "—"}\n" +
                    $"系统：Android {android}" + (extra is not null && extra.Sdk != "—" ? $" (API {extra.Sdk})" : "") + "\n" +
                    $"版本：{extra?.BuildId ?? "—"}\n" +
                    $"序列号：{p.SerialNo}\n" +
                    $"链路：{linkBadge} · {selLink.Serial} (tid={selLink.TransportId})\n" +
                    $"ROOT：{rootText}";

                devices.Add(new DeviceVm(
                    p.SerialNo,
                    model,
                    android,
                    mode,
                    rootRes.Status,
                    rootRes.Detail,
                    copySummary,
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
                    ? $"抓取中 · {active.Session.Info.Model ?? active.Session.Serial} (tid={active.TransportId})"
                    : devices.Count > 0
                        ? $"实时日志流监听中 · {devices.Count} 台设备在线"
                        : "未发现设备 · 请连接 USB 或点击顶栏无线连接";

            return new UiSnapshot(
                devices,
                selected,
                active is not null,
                elapsed,
                active?.TotalBytes ?? 0,
                active?.AnomalyCount ?? 0,
                markers.Length,
                markers,
                _lastScreenshot,
                _screenshotLoading,
                _screenshotError,
                totalLogs,
                Array.Empty<LogRow>(),
                jobs,
                _isBusy,
                _busyText,
                _toasts.ToArray(),
                status,
                _mirrorVersion,
                _liveFrame,
                _liveWidth,
                _liveHeight);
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
        BumpState();

        try
        {
            await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
            var devices = await _adb.GetDevicesAsync(ct).ConfigureAwait(false);
            await _devices.ApplySnapshotAsync(devices, ct).ConfigureAwait(false);
            EnsureManagerRunning();
            ResolveSelected();
            TriggerOnlineProbesForExistingSessions();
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
            BumpState();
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
            _busyText = "正在探测设备能力并启动抓取…";
        }
        BumpState();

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
                if (cap.Caps.Mode == CaptureMode.Root)
                    _rootStates[tid.Value] = new RootProbeResult(RootProbeStatus.Granted, "已通过 su 获取 root (uid=0)");
            }
            SetNotice($"已启动全量抓取（{cap.Caps.Mode} 模式 · tid={tid.Value}），实时日志流继续保持。");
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
            BumpState();
        }
    }

    public async Task<ExportVm?> StopCaptureAsync(CancellationToken ct = default)
    {
        ActiveCapture? cap;
        var tid = ResolveSelected();
        string exportDir;
        lock (_gate)
        {
            if (_isBusy)
                return null;
            if (tid is null || !_captures.TryGetValue(tid.Value, out cap))
                return _lastExport;
            _isBusy = true;
            _busyText = "正在停止抓取并打包诊断 ZIP…";
            exportDir = Settings.ExportDirectory;
        }
        BumpState();

        try
        {
            IReadOnlyList<PerfSample> livePerf;
            lock (_gate)
                livePerf = _devicePerf.TryGetValue(cap.TransportId, out var perfList)
                    ? perfList.ToArray()
                    : Array.Empty<PerfSample>();
            var export = await _coordinator.StopAsync(cap, RedactEnabled, exportDir, livePerf, ct).ConfigureAwait(false);
            // 打包成功后再移除采集条目；失败则保留以便重试
            lock (_gate)
            {
                _captures.Remove(tid.Value);
                _lastExport = export;
            }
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
            BumpState();
        }
    }

    // ---------------- 截屏 / 打点 ----------------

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
        lock (_gate)
        {
            _captures.TryGetValue(tid, out cap);
            _screenshotLoading = true;
            _screenshotError = null;
        }
        BumpState();

        try
        {
            var dir = cap is not null
                ? Path.Combine(cap.WorkDir, "media", "screenshots")
                : Path.Combine(_workRoot, "media", "screenshots");
            Directory.CreateDirectory(dir);

            var stream = await _adb.ExecOutAsync(tid, "screencap -p", ct).ConfigureAwait(false);
            var path = Path.Combine(dir, $"shot_{DateTime.Now:HHmmss_fff}.png");
            await using (stream.ConfigureAwait(false))
            await using (var fs = File.Create(path))
                await stream.CopyToAsync(fs, ct).ConfigureAwait(false);

            if (!IsValidPng(path))
            {
                try { File.Delete(path); } catch { }
                throw new InvalidOperationException("设备未返回有效的 PNG 截图（可能处于锁屏或受 FLAG_SECURE 保护页面）。");
            }

            lock (_gate)
            {
                _lastScreenshot = path;
                _screenshotError = null;
            }
            BumpState();
            return path;
        }
        catch (Exception ex)
        {
            lock (_gate) _screenshotError = ex.Message;
            BumpState();
            throw;
        }
        finally
        {
            lock (_gate) _screenshotLoading = false;
            BumpState();
        }
    }

    private static bool IsValidPng(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length < 8)
            return false;
        Span<byte> header = stackalloc byte[8];
        using var fs = File.OpenRead(path);
        if (fs.Read(header) < 8)
            return false;
        return header.SequenceEqual(PngSignature);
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
        try { _serviceCts.Cancel(); } catch { }

        // 解除订阅，避免旧实例被事件/ProcessExit 强引用而无法回收
        _devices.DeviceOnline -= OnDeviceOnline;
        _devices.DeviceOffline -= OnDeviceOffline;
        AppDomain.CurrentDomain.ProcessExit -= _processExitHandler;

        Task[] liveTasks;
        CancellationTokenSource[] perfCtsList;
        lock (_gate)
        {
            liveTasks = _liveLogTasks.Values.Concat(_livePerfTasks.Values).Concat(_liveMirrorTasks.Values).ToArray();
            perfCtsList = _livePerfCts.Values.Concat(_liveMirrorCts.Values).ToArray();
            _livePerfCts.Clear();
            _liveMirrorCts.Clear();
        }
        foreach (var c in perfCtsList)
        {
            try { c.Cancel(); } catch { }
        }
        if (liveTasks.Length > 0)
        {
            try { await Task.WhenAny(Task.WhenAll(liveTasks), Task.Delay(2000)).ConfigureAwait(false); }
            catch { }
        }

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
        _serviceCts.Dispose();
    }
}
