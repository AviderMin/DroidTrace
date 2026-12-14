namespace DroidTrace.Core.Privilege;

/// <summary>运行时权限事实，用于计算能力集。</summary>
public sealed record DevicePrivilegeFacts(
    bool HasRoot,
    bool ShizukuAvailable,
    bool ShizukuRunsAsRoot);
