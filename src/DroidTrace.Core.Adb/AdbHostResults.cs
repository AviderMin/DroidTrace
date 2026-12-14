namespace DroidTrace.Core.Adb;

/// <summary>无线连接结果状态（避免只抛泛化异常）。</summary>
public enum AdbConnectStatus
{
    Success,
    AlreadyConnected,
    Failed,
    Timeout,
    Unsupported,
}

public sealed record AdbConnectResult(AdbConnectStatus Status, string Message)
{
    public bool IsSuccess => Status is AdbConnectStatus.Success or AdbConnectStatus.AlreadyConnected;
}

public sealed record AdbPairResult(bool Success, string Message);

/// <summary>mDNS 发现的服务（无线调试连接服务或配对服务）。</summary>
public sealed record MdnsService(string Name, string Type, string? Ip, int Port, string Raw);
