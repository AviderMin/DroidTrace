namespace DroidTrace.Core.Adb;

/// <summary>ADB 设备连接状态，对应 devices 输出中的状态字段。</summary>
public enum AdbDeviceState
{
    Unknown,
    Offline,
    Unauthorized,
    Authorizing,
    NoPermissions,
    Device,
    Recovery,
    Sideload,
    Bootloader,
}

/// <summary>设备连接形态：有线 USB / 传统无线 TCP-IP / Android 11+ 无线调试(TLS/mDNS)。</summary>
public enum AdbTransportType
{
    Unknown,
    Usb,
    WirelessTcpIp,
    WirelessTls,
}

/// <summary>
/// 一台通过 ADB 可见的设备。TransportId 是会话主键（同一物理机 USB/Wi-Fi 会有不同 transport_id，
/// 但 Serial 相同），因此内部路由一律使用 <see cref="TransportId"/> 而非 Serial。
/// </summary>
public sealed record AdbDevice
{
    public required string Serial { get; init; }
    public required int TransportId { get; init; }
    public AdbDeviceState State { get; init; }
    public string? Model { get; init; }
    public string? Product { get; init; }
    public string? Device { get; init; }
    public string? Usb { get; init; }
    public AdbTransportType TransportType { get; init; } = AdbTransportType.Unknown;

    public bool IsOnline => State == AdbDeviceState.Device;
}
