namespace DroidTrace.Core.Privilege;

/// <summary>两种抓取权限模式。</summary>
public enum CaptureMode
{
    /// <summary>标准 ADB（uid=2000）。</summary>
    Adb,

    /// <summary>ADB su / Root（uid=0）。</summary>
    Root,
}

public static class CaptureModeExtensions
{
    public static string Badge(this CaptureMode mode) => mode switch
    {
        CaptureMode.Adb => "ADB",
        CaptureMode.Root => "ROOT",
        _ => "?",
    };
}
