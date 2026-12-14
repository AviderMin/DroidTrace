using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;

namespace DroidTrace.App.WinUI.State;

public enum CapturePreset
{
    MaxCapability,
    AppCrash,
    SystemDiagnosis,
}

public sealed record DeviceLinkVm(int TransportId, AdbTransportType Type, bool IsActive)
{
    public string Badge => Type switch
    {
        AdbTransportType.Usb => "USB",
        AdbTransportType.WirelessTcpIp => "Wi-Fi",
        AdbTransportType.WirelessTls => "TLS",
        _ => "?",
    };
}

public sealed record DeviceVm(
    string SerialNo,
    string Model,
    string Android,
    string ModeBadge,
    AdbTransportType SelectedLink,
    IReadOnlyList<DeviceLinkVm> Links,
    bool IsRecording,
    bool IsSelected);

public sealed record LogRow(long Seq, string Time, string Level, string Tag, string Message);

public sealed record JobVm(string JobId, string Status, long Bytes, long DurationMs, string? Error);

public sealed record UiSnapshot(
    IReadOnlyList<DeviceVm> Devices,
    bool Capturing,
    int ElapsedSec,
    long BytesCaptured,
    int AnomalyCount,
    int MarkerCount,
    string? LastScreenshot,
    IReadOnlyList<LogRow> Logs,
    IReadOnlyList<JobVm> Jobs,
    string StatusText)
{
    public static UiSnapshot Empty { get; } = new(
        Array.Empty<DeviceVm>(), false, 0, 0, 0, 0, null,
        Array.Empty<LogRow>(), Array.Empty<JobVm>(), "正在初始化…");
}

public sealed record ExportVm(string ZipPath, string SummaryMarkdown, IReadOnlyList<JobVm> Jobs);
