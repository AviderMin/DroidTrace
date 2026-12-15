using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Packager;
using DroidTrace.Core.Privilege;
using DroidTrace.Core.Scrcpy;

namespace DroidTrace.Cli;

public sealed record CliDeviceDto(
    int TransportId,
    string Serial,
    string? SerialNo,
    string State,
    string TransportType,
    string? Model,
    string? AndroidVersion,
    string RootStatus,
    string? RootDetail);

public sealed record CliDeviceInfoDto(
    int TransportId,
    string Serial,
    string SerialNo,
    string TransportType,
    string Model,
    string Manufacturer,
    string DeviceCode,
    string AndroidVersion,
    int SdkVersion,
    string BuildId,
    string RootStatus,
    string? RootDetail,
    string FormattedSummary);

public sealed record CliProbeDto(
    int TransportId,
    string Serial,
    string CaptureMode,
    string RootStatus,
    string? RootDetail,
    IReadOnlyList<string> EnabledCapabilities,
    IReadOnlyList<string> PlannedJobs);

public sealed record CliScreenshotDto(
    int TransportId,
    string Serial,
    string FilePath,
    long Bytes);

public sealed record CliCaptureJobDto(
    string JobId,
    string Status,
    long BytesWritten,
    long DurationMs,
    string? ErrorMessage);

public sealed record CliCaptureDto(
    int TransportId,
    string Serial,
    string DeviceModel,
    string CaptureMode,
    string Preset,
    bool Redacted,
    int DurationSeconds,
    string ZipPath,
    long ZipSizeBytes,
    string SummaryMarkdown,
    IReadOnlyList<CliCaptureJobDto> Jobs);

public sealed record CliShellDto(
    int TransportId,
    string Serial,
    string Command,
    string Output);

/// <summary>Agent phone-use 操作结果（点按/双击/长按/滑动/滚动/按键/文本/系统动作/应用启停）。</summary>
public sealed record CliPhoneUseDto(
    int TransportId,
    string Serial,
    string Action,
    string? Output,
    string Transport = "adb-input",
    object? Data = null);

public sealed record CliSelectDeviceDto(
    int TransportId,
    string Serial,
    string Model,
    bool TargetLocked,
    string Message);

public sealed record CliAgentStatusDto(
    bool DesktopRunning,
    bool AgentControlEnabled,
    bool AllowAgentShell,
    string AgentState,
    int? TargetTransportId,
    string? TargetModel,
    bool TargetLocked,
    string? ActiveAction,
    object? Mirror,
    object? Devices,
    object? RecentAudit);

public sealed record CliUiTreeDto(
    int TransportId,
    string Serial,
    int ScreenWidth,
    int ScreenHeight,
    int NodeCount,
    IReadOnlyList<UiNodeInfo> Nodes);

public sealed record CliMirrorStatusDto(
    bool DesktopRunning,
    bool AgentControlEnabled,
    int? TransportId,
    string? Serial,
    bool IsStreaming,
    bool IsHardware,
    bool HasControl,
    int Width,
    int Height,
    double Fps,
    string? Decoder);

public sealed record CliTcpIpDto(
    int TransportId,
    string Serial,
    int Port,
    string? DeviceIp,
    AdbConnectResult Result);

public sealed record CliPerfDto(
    int TransportId,
    string Serial,
    bool UsingRoot,
    int SampleCount,
    PerfStats Stats,
    IReadOnlyList<PerfSample> Samples);

/// <summary>无 UI 的 DroidTrace 控制引擎，同时驱动 CLI 子命令与 MCP 工具调用。</summary>
public interface IDroidTraceEngine
{
    Task<IReadOnlyList<CliDeviceDto>> ListDevicesAsync(CancellationToken ct = default);
    Task<CliDeviceInfoDto> GetDeviceInfoAsync(string? deviceSelector, CancellationToken ct = default);
    Task<CliProbeDto> ProbeDeviceAsync(string? deviceSelector, CancellationToken ct = default);
    Task<CliScreenshotDto> TakeScreenshotAsync(string? deviceSelector, string? outPath, CancellationToken ct = default);
    Task<byte[]> GetScreenPngAsync(string? deviceSelector, CancellationToken ct = default);
    Task<CliCaptureDto> CaptureBugreportAsync(
        string? deviceSelector,
        int durationSeconds,
        CapturePreset preset,
        bool redact,
        string? outZipPath,
        CancellationToken ct = default);
    Task<CliShellDto> RunShellAsync(string? deviceSelector, string command, CancellationToken ct = default);
    Task<CliSelectDeviceDto> SelectDeviceAsync(string deviceSelector, CancellationToken ct = default);
    Task<CliAgentStatusDto> GetAgentStatusAsync(string? deviceSelector, CancellationToken ct = default);
    Task<CliPhoneUseDto> TapAsync(string? deviceSelector, int x, int y, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default);
    Task<CliPhoneUseDto> DoubleTapAsync(string? deviceSelector, int x, int y, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default);
    Task<CliPhoneUseDto> LongPressAsync(string? deviceSelector, int x, int y, int durationMs = 650, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default);
    Task<CliPhoneUseDto> SwipeAsync(string? deviceSelector, int x1, int y1, int x2, int y2, int durationMs = 300, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default);
    Task<CliPhoneUseDto> ScrollAsync(string? deviceSelector, int x, int y, double deltaX, double deltaY, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default);
    Task<CliPhoneUseDto> KeyEventAsync(string? deviceSelector, int keyCode, CancellationToken ct = default);
    Task<CliPhoneUseDto> InputTextAsync(string? deviceSelector, string text, CancellationToken ct = default);
    Task<CliPhoneUseDto> DeviceActionAsync(string? deviceSelector, string subAction, CancellationToken ct = default);
    Task<CliPhoneUseDto> LaunchAppAsync(string? deviceSelector, string packageOrComponent, CancellationToken ct = default);
    Task<CliPhoneUseDto> StopAppAsync(string? deviceSelector, string packageName, CancellationToken ct = default);
    Task<CliPhoneUseDto> ListPackagesAsync(string? deviceSelector, string? filter = null, bool thirdPartyOnly = true, CancellationToken ct = default);
    Task<CliPhoneUseDto> GetCurrentAppAsync(string? deviceSelector, CancellationToken ct = default);
    Task<CliUiTreeDto> GetUiTreeAsync(string? deviceSelector, CancellationToken ct = default);
    Task<CliMirrorStatusDto> GetMirrorStatusAsync(string? deviceSelector, CancellationToken ct = default);
    Task<CliPerfDto> GetPerfSnapshotAsync(
        string? deviceSelector,
        int samples = 1,
        int intervalSeconds = 1,
        CancellationToken ct = default);
    Task<IReadOnlyList<MdnsService>> DiscoverWirelessAsync(CancellationToken ct = default);
    Task<AdbConnectResult> ConnectWirelessAsync(string host, int port, CancellationToken ct = default);
    Task<AdbConnectResult> DisconnectWirelessAsync(string host, int port, CancellationToken ct = default);
    Task<AdbPairResult> PairWirelessAsync(string host, int port, string code, CancellationToken ct = default);
    Task<CliTcpIpDto> EnableTcpIpAsync(string? deviceSelector, int port, CancellationToken ct = default);
}

public sealed class DroidTraceEngine : IDroidTraceEngine
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private readonly AdbClient _adb;
    private readonly AgentBridgeClient? _bridge;
    private string? _headlessSelectedDevice;

    public DroidTraceEngine(AdbClient? adb = null, AgentBridgeClient? bridge = null)
    {
        _adb = adb ?? new AdbClient();
        _bridge = bridge ?? (adb is null ? new AgentBridgeClient() : null);
    }

    public static string DefaultExportDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DroidTrace",
        "exports");

    public async Task<IReadOnlyList<CliDeviceDto>> ListDevicesAsync(CancellationToken ct = default)
    {
        await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
        var devices = await _adb.GetDevicesAsync(ct).ConfigureAwait(false);

        var tasks = devices.Select(async d =>
        {
            if (!d.IsOnline)
            {
                return new CliDeviceDto(
                    d.TransportId,
                    d.Serial,
                    null,
                    d.State.ToString(),
                    d.TransportType.ToString(),
                    d.Model,
                    null,
                    RootProbeStatus.Unknown.ToString(),
                    $"设备当前状态为 {d.State}");
            }

            string? serialNo = null;
            string? model = d.Model;
            string? android = null;
            try
            {
                var raw = await _adb.ShellAsync(
                    d.TransportId,
                    "getprop ro.serialno; echo __DTSEP__; getprop ro.product.model; echo __DTSEP__; getprop ro.build.version.release",
                    ct).ConfigureAwait(false);
                var parts = raw.Split(["__DTSEP__"], StringSplitOptions.None);
                if (parts.Length >= 3)
                {
                    serialNo = NullIfBlank(parts[0]);
                    model = NullIfBlank(parts[1]) ?? d.Model;
                    android = NullIfBlank(parts[2]);
                }
            }
            catch
            {
                // 保持基础字段
            }

            var root = await CapabilityProbe.ProbeRootAsync(_adb, d.TransportId, TimeSpan.FromSeconds(5), ct)
                .ConfigureAwait(false);

            return new CliDeviceDto(
                d.TransportId,
                d.Serial,
                serialNo ?? d.Serial,
                d.State.ToString(),
                d.TransportType.ToString(),
                model,
                android,
                root.Status.ToString(),
                root.Detail);
        });

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task<CliDeviceInfoDto> GetDeviceInfoAsync(string? deviceSelector, CancellationToken ct = default)
    {
        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var raw = await _adb.ShellAsync(
            dev.TransportId,
            "getprop ro.serialno; echo __DTSEP__; getprop ro.product.model; echo __DTSEP__; getprop ro.product.manufacturer; echo __DTSEP__; getprop ro.product.device; echo __DTSEP__; getprop ro.build.version.release; echo __DTSEP__; getprop ro.build.version.sdk; echo __DTSEP__; getprop ro.build.display.id",
            ct).ConfigureAwait(false);
        var parts = raw.Split(["__DTSEP__"], StringSplitOptions.None);

        string At(int idx, string fallback = "—")
            => idx < parts.Length && !string.IsNullOrWhiteSpace(parts[idx]) ? parts[idx].Trim() : fallback;

        var serialNo = At(0, dev.Serial);
        var model = At(1, dev.Model ?? "Android");
        var manufacturer = At(2);
        var deviceCode = At(3, dev.Device ?? "—");
        var android = At(4);
        var sdk = int.TryParse(At(5, "0"), out var s) ? s : 0;
        var buildId = At(6);
        var root = await CapabilityProbe.ProbeRootAsync(_adb, dev.TransportId, null, ct).ConfigureAwait(false);

        var summary =
            $"机型：{model} ({manufacturer})\n" +
            $"代号：{deviceCode}\n" +
            $"系统：Android {android} (API {sdk})\n" +
            $"版本：{buildId}\n" +
            $"序列号：{serialNo}\n" +
            $"链路：{dev.TransportType} · {dev.Serial} (tid={dev.TransportId})\n" +
            $"ROOT：{root.Status} ({root.Detail})";

        return new CliDeviceInfoDto(
            dev.TransportId,
            dev.Serial,
            serialNo,
            dev.TransportType.ToString(),
            model,
            manufacturer,
            deviceCode,
            android,
            sdk,
            buildId,
            root.Status.ToString(),
            root.Detail,
            summary);
    }

    public async Task<CliProbeDto> ProbeDeviceAsync(string? deviceSelector, CancellationToken ct = default)
    {
        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var root = await CapabilityProbe.ProbeRootAsync(_adb, dev.TransportId, null, ct).ConfigureAwait(false);
        var hasRoot = root.Status == RootProbeStatus.Granted;

        ICaptureProvider provider = hasRoot
            ? new AdbSuProvider(_adb, dev.TransportId)
            : new AdbProvider(_adb, dev.TransportId);
        var caps = await provider.ProbeAsync(ct).ConfigureAwait(false);
        var plan = provider.BuildPlan(caps);

        return new CliProbeDto(
            dev.TransportId,
            dev.Serial,
            caps.Mode.ToString(),
            root.Status.ToString(),
            root.Detail,
            caps.Enabled.Select(c => c.ToString()).OrderBy(x => x).ToArray(),
            plan.Jobs.Select(j => $"{j.Id} -> {j.RelativePath}").ToArray());
    }

    public async Task<CliScreenshotDto> TakeScreenshotAsync(string? deviceSelector, string? outPath, CancellationToken ct = default)
    {
        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var target = string.IsNullOrWhiteSpace(outPath)
            ? Path.Combine(DefaultExportDirectory, $"shot_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png")
            : Path.GetFullPath(outPath);
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // 先写临时文件，校验通过后再原子替换，避免校验失败时误删用户已有文件。
        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var stream = await _adb.ExecOutAsync(dev.TransportId, "screencap -p", ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            await using (var fs = File.Create(temp))
                await stream.CopyToAsync(fs, ct).ConfigureAwait(false);

            if (!IsValidPng(temp))
                throw new InvalidOperationException("设备未返回有效的 PNG 截图（可能处于锁屏或受 FLAG_SECURE 保护页面）。");

            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理尽力而为 */ }
            throw;
        }

        return new CliScreenshotDto(dev.TransportId, dev.Serial, target, new FileInfo(target).Length);
    }

    /// <summary>截取当前屏幕 PNG 原始字节（桌面端活跃投屏时优先零等待读 GPU 帧，否则回退 ADB screencap）。</summary>
    public async Task<byte[]> GetScreenPngAsync(string? deviceSelector, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var frame = await _bridge.TryGetScreenAsync(deviceSelector, ct).ConfigureAwait(false);
            if (frame is { Png.Length: > 8 })
                return frame.Png;
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var stream = await _adb.ExecOutAsync(dev.TransportId, "screencap -p", ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        using (var ms = new MemoryStream())
        {
            await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
        }
    }

    public async Task<CliCaptureDto> CaptureBugreportAsync(
        string? deviceSelector,
        int durationSeconds,
        CapturePreset preset,
        bool redact,
        string? outZipPath,
        CancellationToken ct = default)
    {
        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var seconds = Math.Clamp(durationSeconds, 1, 600);

        var facts = await CapabilityProbe.DetectAsync(_adb, dev.TransportId, ct).ConfigureAwait(false);
        ICaptureProvider provider = facts.HasRoot
            ? new AdbSuProvider(_adb, dev.TransportId)
            : new AdbProvider(_adb, dev.TransportId);
        var caps = await provider.ProbeAsync(ct).ConfigureAwait(false);
        var plan = CapturePresetFilter.Apply(provider.BuildPlan(caps), preset);

        var workDir = Path.Combine(Path.GetTempPath(), $"droidtrace_cli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);
        var startedAt = DateTimeOffset.Now;

        try
        {
            var runner = new CaptureRunner(_adb, dev.TransportId, workDir);
            using var durationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            durationCts.CancelAfter(TimeSpan.FromSeconds(seconds));

            try
            {
                await runner.RunAsync(plan, null, durationCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 到达预设抓取时长，正常结束并继续打包
            }

            ct.ThrowIfCancellationRequested();

            var props = ReadProps(Path.Combine(workDir, "dumps", "props.txt"));
            string G(string k, string fallback = "—") => props.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
            var serialNo = G("ro.serialno", dev.Serial);
            var redactLiterals = new[] { serialNo, dev.Serial }
                .Where(x => !string.IsNullOrWhiteSpace(x) && x.Length >= 4)
                .Distinct()
                .ToArray();
            var options = redact ? new RedactionOptions(Literals: redactLiterals) : RedactionOptions.None;

            var device = new DeviceSummary(
                G("ro.product.model", dev.Model ?? "—"),
                G("ro.product.manufacturer", "—"),
                G("ro.build.version.release", "—"),
                int.TryParse(G("ro.build.version.sdk", "0"), out var sdk) ? sdk : 0,
                G("ro.build.display.id", "—"),
                G("ro.kernel.version", "—"),
                serialNo,
                dev.TransportType.ToString(),
                $"{dev.Serial} / tid={dev.TransportId}");

            var files = Directory.Exists(workDir)
                ? Directory.GetFiles(workDir, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(workDir, f)).ToArray()
                : Array.Empty<string>();

            var stoppedAt = DateTimeOffset.Now;
            var perfStats = PerfMetricsCsv.ReadStats(Path.Combine(workDir, "perf", "perf_metrics.csv"));
            var summary = new CaptureSummary
            {
                Title = "DroidTrace 诊断报告",
                Mode = caps.Mode,
                Device = device,
                StartedAt = startedAt,
                StoppedAt = stoppedAt,
                Files = files,
                JobResults = runner.Results,
                Markers = Array.Empty<TimelineMarker>(),
                PerfStats = perfStats.SampleCount > 0 ? perfStats : null,
            };

            var manifestFiles = new List<ManifestFile>();
            foreach (var f in files)
            {
                var full = Path.Combine(workDir, f);
                if (File.Exists(full))
                    manifestFiles.Add(await ManifestBuilder.DescribeFileAsync(f, full, options, ct).ConfigureAwait(false));
            }
            var manifest = ManifestBuilder.Build(device, caps.Mode, startedAt, stoppedAt,
                caps.Enabled, manifestFiles, runner.Results);
            var summaryMd = SummaryBuilder.Build(summary);

            var targetZip = string.IsNullOrWhiteSpace(outZipPath)
                ? Path.Combine(DefaultExportDirectory, $"DroidTrace_{DateTime.Now:yyyyMMdd_HHmmss}.zip")
                : Path.GetFullPath(outZipPath);
            Directory.CreateDirectory(Path.GetDirectoryName(targetZip)!);

            var zipPath = await new ZipPackager(options).PackageAsync(workDir, targetZip, new Dictionary<string, string>
            {
                ["summary.md"] = summaryMd,
                ["manifest.json"] = ManifestBuilder.Serialize(manifest),
            }, ct).ConfigureAwait(false);

            var jobs = runner.Results
                .OrderBy(r => r.JobId)
                .Select(r => new CliCaptureJobDto(r.JobId, r.Status.ToString(), r.BytesWritten, r.DurationMs, r.ErrorMessage))
                .ToArray();

            var summaryForDto = Redactor.Redact(summaryMd, options);
            var serialForDto = Redactor.Redact(dev.Serial, options);

            return new CliCaptureDto(
                dev.TransportId,
                serialForDto,
                device.Model,
                caps.Mode.ToString(),
                preset.ToString(),
                redact,
                seconds,
                zipPath,
                File.Exists(zipPath) ? new FileInfo(zipPath).Length : 0,
                summaryForDto,
                jobs);
        }
        finally
        {
            try { Directory.Delete(workDir, true); } catch { }
        }
    }

    public async Task<CliShellDto> RunShellAsync(string? deviceSelector, string command, CancellationToken ct = default)
    {
        var policy = AgentCommandPolicy.EvaluateShellCommand(command, allowRootEscalation: false);
        if (!policy.Allowed)
            throw new InvalidOperationException(policy.Reason ?? "命令被安全策略拦截。");

        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteShellAsync(deviceSelector, command, 15, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliShellDto(r.TransportId, r.Serial, r.Command, r.Output);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        var output = await _adb.ShellAsync(dev.TransportId, command, timeoutCts.Token).ConfigureAwait(false);
        return new CliShellDto(dev.TransportId, dev.Serial, command, AgentCommandPolicy.SanitizeOutput(output));
    }

    public async Task<CliSelectDeviceDto> SelectDeviceAsync(string deviceSelector, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deviceSelector))
            throw new ArgumentException("device 不能为空，请提供 transport_id 或设备序列号。", nameof(deviceSelector));

        if (_bridge is not null)
        {
            var raw = await _bridge.TrySelectDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
            if (raw is { ValueKind: System.Text.Json.JsonValueKind.Object } obj)
            {
                return new CliSelectDeviceDto(
                    obj.TryGetProperty("transportId", out var t) ? t.GetInt32() : 0,
                    obj.TryGetProperty("serial", out var s) ? s.GetString() ?? "" : "",
                    obj.TryGetProperty("model", out var m) ? m.GetString() ?? "" : "",
                    obj.TryGetProperty("targetLocked", out var l) && l.GetBoolean(),
                    obj.TryGetProperty("message", out var msg) ? msg.GetString() ?? "已切换目标设备" : "已切换目标设备");
            }
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        _headlessSelectedDevice = dev.TransportId.ToString();
        return new CliSelectDeviceDto(
            dev.TransportId,
            dev.Serial,
            dev.Model ?? dev.Serial,
            false,
            $"无头模式：已将当前会话默认目标设备设为 {dev.Model ?? dev.Serial} (tid={dev.TransportId})。");
    }

    public async Task<CliAgentStatusDto> GetAgentStatusAsync(string? deviceSelector, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var raw = await _bridge.TryGetStatusAsync(deviceSelector, ct).ConfigureAwait(false);
            if (raw is { ValueKind: System.Text.Json.JsonValueKind.Object } obj)
            {
                return new CliAgentStatusDto(
                    DesktopRunning: true,
                    AgentControlEnabled: obj.TryGetProperty("agentControlEnabled", out var ac) && ac.GetBoolean(),
                    AllowAgentShell: !obj.TryGetProperty("allowAgentShell", out var sh) || sh.GetBoolean(),
                    AgentState: obj.TryGetProperty("agentState", out var st) ? st.GetString() ?? "Ready" : "Ready",
                    TargetTransportId: obj.TryGetProperty("agentTargetTransportId", out var tt) && tt.ValueKind == System.Text.Json.JsonValueKind.Number ? tt.GetInt32() : null,
                    TargetModel: obj.TryGetProperty("agentTargetModel", out var tm) ? tm.GetString() : null,
                    TargetLocked: obj.TryGetProperty("agentTargetLocked", out var tl) && tl.GetBoolean(),
                    ActiveAction: obj.TryGetProperty("activeAction", out var aa) ? aa.GetString() : null,
                    Mirror: obj.TryGetProperty("mirror", out var mir) ? mir.Clone() : null,
                    Devices: obj.TryGetProperty("devices", out var devs) ? devs.Clone() : null,
                    RecentAudit: obj.TryGetProperty("recentAudit", out var aud) ? aud.Clone() : null);
            }
        }

        var list = await ListDevicesAsync(ct).ConfigureAwait(false);
        var active = string.IsNullOrWhiteSpace(_headlessSelectedDevice)
            ? list.FirstOrDefault()
            : list.FirstOrDefault(d => d.TransportId.ToString() == _headlessSelectedDevice || string.Equals(d.Serial, _headlessSelectedDevice, StringComparison.OrdinalIgnoreCase))
              ?? list.FirstOrDefault();

        return new CliAgentStatusDto(
            DesktopRunning: false,
            AgentControlEnabled: true,
            AllowAgentShell: true,
            AgentState: "HeadlessReady",
            TargetTransportId: active?.TransportId,
            TargetModel: active?.Model,
            TargetLocked: false,
            ActiveAction: null,
            Mirror: null,
            Devices: list,
            RecentAudit: Array.Empty<object>());
    }

    public async Task<CliPhoneUseDto> TapAsync(
        string? deviceSelector, int x, int y, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "tap", x, y, coordWidth, coordHeight }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var output = await _adb.TapAsync(dev.TransportId, x, y, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "tap", output);
    }

    public async Task<CliPhoneUseDto> DoubleTapAsync(
        string? deviceSelector, int x, int y, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "double_tap", x, y, coordWidth, coordHeight }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        await _adb.TapAsync(dev.TransportId, x, y, ct).ConfigureAwait(false);
        await Task.Delay(75, ct).ConfigureAwait(false);
        var output = await _adb.TapAsync(dev.TransportId, x, y, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "double_tap", output);
    }

    public async Task<CliPhoneUseDto> LongPressAsync(
        string? deviceSelector, int x, int y, int durationMs = 650, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
    {
        var dur = Math.Clamp(durationMs, 200, 5000);
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "long_press", x, y, durationMs = dur, coordWidth, coordHeight }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var output = await _adb.SwipeAsync(dev.TransportId, x, y, x, y, dur, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "long_press", output);
    }

    public async Task<CliPhoneUseDto> SwipeAsync(
        string? deviceSelector, int x1, int y1, int x2, int y2, int durationMs = 300, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "swipe", x1, y1, x2, y2, durationMs, coordWidth, coordHeight }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var output = await _adb.SwipeAsync(dev.TransportId, x1, y1, x2, y2, durationMs, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "swipe", output);
    }

    public async Task<CliPhoneUseDto> ScrollAsync(
        string? deviceSelector, int x, int y, double deltaX, double deltaY, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "scroll", x, y, deltaX, deltaY, coordWidth, coordHeight }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var dx = (int)Math.Round(Math.Clamp(deltaX, -1, 1) * 350);
        var dy = (int)Math.Round(Math.Clamp(deltaY, -1, 1) * 550);
        var output = await _adb.SwipeAsync(dev.TransportId, x, y, Math.Max(0, x + dx), Math.Max(0, y + dy), 260, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "scroll", output);
    }

    public async Task<CliPhoneUseDto> KeyEventAsync(string? deviceSelector, int keyCode, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "key_event", keyCode }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var output = await _adb.KeyEventAsync(dev.TransportId, keyCode, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "key_event", output);
    }

    public async Task<CliPhoneUseDto> InputTextAsync(string? deviceSelector, string text, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "input_text", text }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var output = await _adb.InputTextAsync(dev.TransportId, text, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "input_text", output);
    }

    public async Task<CliPhoneUseDto> DeviceActionAsync(string? deviceSelector, string subAction, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(subAction))
            throw new ArgumentException("subAction 不能为空。", nameof(subAction));

        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "device_action", subAction }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var sub = subAction.Trim().ToLowerInvariant();
        string output = sub switch
        {
            "home" => await _adb.KeyEventAsync(dev.TransportId, 3, ct).ConfigureAwait(false),
            "back" => await _adb.KeyEventAsync(dev.TransportId, 4, ct).ConfigureAwait(false),
            "recents" or "app_switch" => await _adb.KeyEventAsync(dev.TransportId, 187, ct).ConfigureAwait(false),
            "wake" => await _adb.KeyEventAsync(dev.TransportId, 224, ct).ConfigureAwait(false),
            "sleep" => await _adb.KeyEventAsync(dev.TransportId, 223, ct).ConfigureAwait(false),
            "expand_notifications" => await _adb.ShellAsync(dev.TransportId, "cmd statusbar expand-notifications", ct).ConfigureAwait(false),
            "collapse_panels" => await _adb.ShellAsync(dev.TransportId, "cmd statusbar collapse", ct).ConfigureAwait(false),
            _ => throw new ArgumentException($"未知或当前模式不支持的 device_action：'{subAction}'"),
        };
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "device_action", output);
    }

    public async Task<CliPhoneUseDto> LaunchAppAsync(string? deviceSelector, string packageOrComponent, CancellationToken ct = default)
    {
        var pkg = (packageOrComponent ?? "").Trim();
        if (!AgentCommandPolicy.IsValidPackageName(pkg) && !AgentCommandPolicy.IsValidComponentName(pkg))
            throw new ArgumentException($"非法包名或组件名：'{packageOrComponent}'");

        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "launch_app", package = pkg }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var cmd = AgentCommandPolicy.IsValidComponentName(pkg)
            ? $"am start -n {pkg}"
            : $"monkey -p {pkg} -c android.intent.category.LAUNCHER 1";
        var output = await _adb.ShellAsync(dev.TransportId, cmd, ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "launch_app", output, "adb-am");
    }

    public async Task<CliPhoneUseDto> StopAppAsync(string? deviceSelector, string packageName, CancellationToken ct = default)
    {
        var pkg = (packageName ?? "").Trim();
        if (!AgentCommandPolicy.IsValidPackageName(pkg))
            throw new ArgumentException($"非法包名：'{packageName}'");

        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "stop_app", package = pkg }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var output = await _adb.ShellAsync(dev.TransportId, $"am force-stop {pkg}", ct).ConfigureAwait(false);
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "stop_app", output, "adb-am");
    }

    public async Task<CliPhoneUseDto> ListPackagesAsync(string? deviceSelector, string? filter = null, bool thirdPartyOnly = true, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "list_packages", filter, thirdPartyOnly }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport, r.Data);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var raw = await _adb.ShellAsync(dev.TransportId, thirdPartyOnly ? "pm list packages -3" : "pm list packages", ct).ConfigureAwait(false);
        var f = filter?.Trim();
        var pkgs = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.StartsWith("package:", StringComparison.Ordinal) ? l[8..].Trim() : l.Trim())
            .Where(p => !string.IsNullOrEmpty(p) && (string.IsNullOrEmpty(f) || p.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToArray();
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "list_packages", null, "adb-pm", pkgs);
    }

    public async Task<CliPhoneUseDto> GetCurrentAppAsync(string? deviceSelector, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var r = await _bridge.TryExecuteActionAsync(new { device = deviceSelector, action = "get_current_app" }, ct).ConfigureAwait(false);
            if (r is not null)
                return new CliPhoneUseDto(r.TransportId, r.Serial, r.Action, r.Output, r.Transport, r.Data);
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var raw = await _adb.ShellAsync(dev.TransportId, "dumpsys window | grep -E 'mCurrentFocus|mFocusedApp|mScreenOn|mAwake' | head -n 8", ct).ConfigureAwait(false);
        var (w, h) = await GetPhysicalSizeAsync(dev.TransportId, ct).ConfigureAwait(false);
        var focusLine = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(l => l.Contains('/'));
        string? pkg = null, act = null;
        if (!string.IsNullOrWhiteSpace(focusLine))
        {
            var m = System.Text.RegularExpressions.Regex.Match(focusLine, @"([A-Za-z][A-Za-z0-9_.]*)/([A-Za-z0-9_.$]+)");
            if (m.Success) { pkg = m.Groups[1].Value; act = m.Groups[2].Value; }
        }
        return new CliPhoneUseDto(dev.TransportId, dev.Serial, "get_current_app", null, "adb-dumpsys", new { package = pkg, activity = act, screenWidth = w, screenHeight = h });
    }

    public async Task<CliUiTreeDto> GetUiTreeAsync(string? deviceSelector, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var raw = await _bridge.TryGetUiTreeAsync(deviceSelector, ct).ConfigureAwait(false);
            if (raw is { ValueKind: System.Text.Json.JsonValueKind.Object } obj)
            {
                var dto = System.Text.Json.JsonSerializer.Deserialize<CliUiTreeDto>(
                    obj.GetRawText(),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (dto is not null)
                    return dto;
            }
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var xml = await _adb.ShellAsync(
            dev.TransportId,
            "uiautomator dump /data/local/tmp/dt_uidump.xml >/dev/null 2>&1 && cat /data/local/tmp/dt_uidump.xml && rm -f /data/local/tmp/dt_uidump.xml",
            ct).ConfigureAwait(false);
        var (w, h) = await GetPhysicalSizeAsync(dev.TransportId, ct).ConfigureAwait(false);
        var nodes = UiTreeParser.Parse(xml, maxNodes: 200);
        return new CliUiTreeDto(dev.TransportId, dev.Serial, w, h, nodes.Count, nodes);
    }

    public async Task<CliMirrorStatusDto> GetMirrorStatusAsync(string? deviceSelector, CancellationToken ct = default)
    {
        if (_bridge is not null)
        {
            var status = await _bridge.TryGetStatusAsync(deviceSelector, ct).ConfigureAwait(false);
            if (status is { ValueKind: System.Text.Json.JsonValueKind.Object } obj)
            {
                var enabled = obj.TryGetProperty("agentControlEnabled", out var ac) && ac.GetBoolean();
                int? tid = null;
                string? serial = null;
                if (obj.TryGetProperty("device", out var devEl) && devEl.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    if (devEl.TryGetProperty("transportId", out var t)) tid = t.GetInt32();
                    if (devEl.TryGetProperty("serial", out var s)) serial = s.GetString();
                }

                bool streaming = false, hw = false, hasCtrl = false;
                int w = 0, h = 0;
                double fps = 0;
                string? decoder = null;
                if (obj.TryGetProperty("mirror", out var mirEl) && mirEl.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    if (mirEl.TryGetProperty("isStreaming", out var p1)) streaming = p1.GetBoolean();
                    if (mirEl.TryGetProperty("isHardware", out var p2)) hw = p2.GetBoolean();
                    if (mirEl.TryGetProperty("hasControl", out var p3)) hasCtrl = p3.GetBoolean();
                    if (mirEl.TryGetProperty("width", out var p4)) w = p4.GetInt32();
                    if (mirEl.TryGetProperty("height", out var p5)) h = p5.GetInt32();
                    if (mirEl.TryGetProperty("fps", out var p6)) fps = p6.GetDouble();
                    if (mirEl.TryGetProperty("decoder", out var p7)) decoder = p7.GetString();
                }

                return new CliMirrorStatusDto(true, enabled, tid, serial, streaming, hw, hasCtrl, w, h, fps, decoder);
            }
        }

        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var (pw, ph) = await GetPhysicalSizeAsync(dev.TransportId, ct).ConfigureAwait(false);
        return new CliMirrorStatusDto(false, true, dev.TransportId, dev.Serial, false, false, false, pw, ph, 0, null);
    }

    private async Task<(int W, int H)> GetPhysicalSizeAsync(int tid, CancellationToken ct)
    {
        try
        {
            var raw = await _adb.ShellAsync(tid, "wm size", ct).ConfigureAwait(false);
            foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                var colon = line.LastIndexOf(':');
                if (colon < 0) continue;
                var parts = line[(colon + 1)..].Trim().Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w > 0 && h > 0)
                    return (w, h);
            }
        }
        catch { }
        return (1080, 2400);
    }

    public async Task<CliPerfDto> GetPerfSnapshotAsync(
        string? deviceSelector,
        int samples = 1,
        int intervalSeconds = 1,
        CancellationToken ct = default)
    {
        var count = Math.Clamp(samples, 1, 60);
        var interval = Math.Clamp(intervalSeconds, 1, 60);
        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var facts = await CapabilityProbe.DetectAsync(_adb, dev.TransportId, ct).ConfigureAwait(false);
        var useRoot = facts.HasRoot;

        var cmd = count == 1
            ? PerfSamplerScript.BuildSingleShotCommand(useRoot)
            : PerfSamplerScript.BuildStreamCommand(useRoot, interval);

        var collected = new List<PerfSample>(count);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(count * interval + 10));
        var token = timeoutCts.Token;

        var stream = await _adb.ExecOutAsync(dev.TransportId, cmd, token).ConfigureAwait(false);
        try
        {
            await using (stream.ConfigureAwait(false))
            await using (token.Register(() => { try { stream.Dispose(); } catch { } }))
            using (var sr = new StreamReader(stream))
            {
                while (collected.Count < count && !token.IsCancellationRequested)
                {
                    var line = await sr.ReadLineAsync(token).ConfigureAwait(false);
                    if (line is null)
                        break;

                    var sample = PerfMetricsParser.ParseLine(line, collected.Count + 1);
                    if (sample is not null)
                        collected.Add(sample);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && collected.Count > 0)
        {
            // 已采集到部分样本时容忍超时收尾
        }

        var stats = PerfMetricsCsv.Summarize(collected);
        return new CliPerfDto(dev.TransportId, dev.Serial, useRoot, collected.Count, stats, collected);
    }

    public async Task<IReadOnlyList<MdnsService>> DiscoverWirelessAsync(CancellationToken ct = default)
    {
        await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
        return await _adb.ListMdnsServicesAsync(ct).ConfigureAwait(false);
    }

    public async Task<AdbConnectResult> ConnectWirelessAsync(string host, int port, CancellationToken ct = default)
    {
        await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
        return await _adb.ConnectAsync(host, port, ct).ConfigureAwait(false);
    }

    public async Task<AdbConnectResult> DisconnectWirelessAsync(string host, int port, CancellationToken ct = default)
    {
        await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
        return await _adb.DisconnectAsync(host, port, ct).ConfigureAwait(false);
    }

    public async Task<AdbPairResult> PairWirelessAsync(string host, int port, string code, CancellationToken ct = default)
    {
        await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
        return await _adb.PairAsync(host, port, code, ct).ConfigureAwait(false);
    }

    public async Task<CliTcpIpDto> EnableTcpIpAsync(string? deviceSelector, int port, CancellationToken ct = default)
    {
        var dev = await ResolveDeviceAsync(deviceSelector, ct).ConfigureAwait(false);
        var result = await _adb.EnableTcpIpAsync(dev.TransportId, port, ct).ConfigureAwait(false);
        string? ip = null;
        if (result.IsSuccess)
        {
            ip = await _adb.GetDeviceIpAsync(dev.TransportId, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(ip))
            {
                try { await _adb.ConnectAsync(ip, port, ct).ConfigureAwait(false); } catch { }
            }
        }
        return new CliTcpIpDto(dev.TransportId, dev.Serial, port, ip, result);
    }

    private async Task<AdbDevice> ResolveDeviceAsync(string? selector, CancellationToken ct)
    {
        await _adb.EnsureServerAsync(ct).ConfigureAwait(false);
        var online = (await _adb.GetDevicesAsync(ct).ConfigureAwait(false))
            .Where(d => d.IsOnline)
            .ToArray();

        if (online.Length == 0)
            throw new InvalidOperationException("未检测到在线 Android 设备（请检查 USB 调试或无线连接）。");

        var effectiveSelector = string.IsNullOrWhiteSpace(selector) ? _headlessSelectedDevice : selector;

        if (string.IsNullOrWhiteSpace(effectiveSelector))
        {
            if (online.Length == 1)
                return online[0];
            var list = string.Join(", ", online.Select(d => $"{d.TransportId}:{d.Serial}({d.Model ?? "?"})"));
            throw new InvalidOperationException($"当前有 {online.Length} 台设备在线，请先调用 select_device 或通过 device 参数指定 transport_id 或序列号：{list}");
        }

        var key = effectiveSelector.Trim();
        if (int.TryParse(key, out var tid))
        {
            var byTid = online.FirstOrDefault(d => d.TransportId == tid);
            if (byTid is not null)
                return byTid;
        }

        var bySerial = online.FirstOrDefault(d => string.Equals(d.Serial, key, StringComparison.OrdinalIgnoreCase));
        if (bySerial is not null)
            return bySerial;

        foreach (var d in online)
        {
            try
            {
                var sn = (await _adb.ShellAsync(d.TransportId, "getprop ro.serialno", ct).ConfigureAwait(false)).Trim();
                if (string.Equals(sn, key, StringComparison.OrdinalIgnoreCase))
                    return d;
            }
            catch
            {
                // ignore
            }
        }

        throw new InvalidOperationException($"未找到匹配 '{selector}' 的在线设备。");
    }

    private static string? NullIfBlank(string s)
    {
        var t = s.Trim();
        return string.IsNullOrWhiteSpace(t) ? null : t;
    }

    private static bool IsValidPng(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length < 8)
            return false;
        Span<byte> header = stackalloc byte[8];
        using var fs = File.OpenRead(path);
        return fs.Read(header) >= 8 && header.SequenceEqual(PngSignature);
    }

    private static Dictionary<string, string> ReadProps(string path)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path))
            return dict;
        foreach (var line in File.ReadLines(path))
        {
            var l = line.Trim();
            if (!l.StartsWith('['))
                continue;
            var close = l.IndexOf(']');
            if (close <= 1)
                continue;
            var key = l[1..close];
            var rest = l[(close + 1)..].Trim();
            if (rest.StartsWith('[') && rest.EndsWith(']'))
                dict[key] = rest[1..^1];
        }
        return dict;
    }
}
