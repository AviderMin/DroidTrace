namespace DroidTrace.Core.Adb;

/// <summary>ADB 服务端返回 FAIL 或协议异常时抛出。</summary>
public sealed class AdbException : Exception
{
    public AdbException(string message) : base(message) { }
    public AdbException(string message, Exception inner) : base(message, inner) { }
}
