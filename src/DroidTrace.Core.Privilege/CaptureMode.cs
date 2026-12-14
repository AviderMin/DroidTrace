namespace DroidTrace.Core.Privilege;

/// <summary>三种抓取权限模式。</summary>
public enum CaptureMode
{
    /// <summary>标准 ADB（uid=2000）。</summary>
    Adb,

    /// <summary>经手机端 Companion App 桥接的 Shizuku API 模式。</summary>
    Shizuku,

    /// <summary>ADB su / Root（uid=0）。</summary>
    Root,
}

public static class CaptureModeExtensions
{
    public static string Badge(this CaptureMode mode) => mode switch
    {
        CaptureMode.Adb => "ADB",
        CaptureMode.Shizuku => "SHIZUKU",
        CaptureMode.Root => "ROOT",
        _ => "?",
    };
}
