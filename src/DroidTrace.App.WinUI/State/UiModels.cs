using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;

namespace DroidTrace.App.WinUI.State;

public sealed record DeviceLinkVm(int TransportId, AdbTransportType Type, string Serial, bool IsActive)
{
    public string Badge => Type switch
    {
        AdbTransportType.Usb => "USB",
        AdbTransportType.WirelessTcpIp => "Wi-Fi",
        AdbTransportType.WirelessTls => "TLS",
        _ => "未知",
    };
}

public sealed record DeviceVm(
    string SerialNo,
    string Model,
    string Android,
    string ModeBadge,
    RootProbeStatus RootStatus,
    string? RootDetail,
    string CopySummaryText,
    int ActiveTransportId,
    string Endpoint,
    AdbTransportType SelectedLink,
    IReadOnlyList<DeviceLinkVm> Links,
    bool IsRecording,
    bool IsSelected,
    bool IsAgentTarget = false,
    bool IsAgentLocked = false,
    bool IsAgentActive = false,
    string? AgentActionHint = null);

public sealed record LogRow(long Seq, string Time, string Level, string Tag, string Message);

public sealed record JobVm(string JobId, string Status, long Bytes, long DurationMs, string? Error);

public sealed record MarkerVm(string Label, long ElapsedMs, string? ScreenshotPath, DateTimeOffset Timestamp);

public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record ToastItem(long Id, string Title, string Message, ToastKind Kind, DateTimeOffset ExpiresAt);

public enum AgentControlState
{
    Paused,
    Ready,
    Executing,
}

public sealed record AgentAuditEntry(
    long Id,
    DateTimeOffset Timestamp,
    int? TransportId,
    string DeviceModel,
    string Action,
    string Summary,
    string Status,
    long DurationMs);

public sealed record AgentStateVm(
    bool ControlEnabled,
    bool ShellEnabled,
    int? TargetTransportId,
    string? TargetModel,
    string? TargetSerial,
    bool TargetLocked,
    AgentControlState State,
    string? ActiveActionSummary,
    IReadOnlyList<AgentAuditEntry> RecentAudit)
{
    public static AgentStateVm Empty { get; } = new(
        true,
        true,
        null,
        null,
        null,
        false,
        AgentControlState.Ready,
        null,
        Array.Empty<AgentAuditEntry>());
}

/// <summary>Agent 介入操作的实时视觉轨迹事件（归一化坐标 0..1）。</summary>
public sealed record AgentVisualAction(
    long Id,
    string Action,
    string Summary,
    double? X1,
    double? Y1,
    double? X2,
    double? Y2,
    DateTimeOffset Timestamp);

/// <summary>左侧实时投屏视图状态快照。</summary>
public sealed record LiveMirrorVm(
    int? TransportId,
    bool IsConnecting,
    bool IsStreaming,
    bool IsHardware,
    bool HasControl,
    bool InputPermissionMissing,
    int Width,
    int Height,
    double Fps,
    long FrameCount,
    string DecoderName,
    string? Error,
    bool AgentControlEnabled,
    AgentVisualAction? LastAgentAction)
{
    public static LiveMirrorVm Empty { get; } = new(
        null,
        false,
        false,
        false,
        false,
        false,
        0,
        0,
        0,
        0,
        "",
        null,
        true,
        null);
}

public sealed record UiSnapshot(
    IReadOnlyList<DeviceVm> Devices,
    int? SelectedTransportId,
    bool Capturing,
    int ElapsedSec,
    long BytesCaptured,
    int AnomalyCount,
    int MarkerCount,
    IReadOnlyList<MarkerVm> Markers,
    string? LastScreenshot,
    bool ScreenshotLoading,
    string? ScreenshotError,
    int TotalLogCount,
    IReadOnlyList<LogRow> Logs,
    IReadOnlyList<JobVm> Jobs,
    bool IsBusy,
    string? BusyText,
    IReadOnlyList<ToastItem> Toasts,
    string StatusText,
    LiveMirrorVm Mirror,
    AgentStateVm Agent)
{
    public static UiSnapshot Empty { get; } = new(
        Array.Empty<DeviceVm>(),
        null,
        false,
        0,
        0,
        0,
        0,
        Array.Empty<MarkerVm>(),
        null,
        false,
        null,
        0,
        Array.Empty<LogRow>(),
        Array.Empty<JobVm>(),
        false,
        null,
        Array.Empty<ToastItem>(),
        "正在初始化…",
        LiveMirrorVm.Empty,
        AgentStateVm.Empty);
}

public sealed record ExportVm(
    string ZipPath,
    long ZipSizeBytes,
    string DeviceModel,
    int ElapsedSec,
    int MarkerCount,
    int AnomalyCount,
    string SummaryMarkdown,
    IReadOnlyList<JobVm> Jobs);

public sealed record PerfSnapshotVm(
    PerfSample? Latest,
    PerfStats Stats,
    IReadOnlyList<PerfSample> Samples,
    bool UsingRoot)
{
    public static PerfSnapshotVm Empty { get; } = new(
        null,
        PerfStats.Empty,
        Array.Empty<PerfSample>(),
        false);
}
