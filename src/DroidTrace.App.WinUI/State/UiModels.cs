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
    bool IsSelected);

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
    long LiveMirrorVersion,
    Microsoft.UI.Xaml.Media.ImageSource? LiveMirrorFrame,
    int LiveMirrorWidth,
    int LiveMirrorHeight)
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
        0,
        null,
        0,
        0);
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
