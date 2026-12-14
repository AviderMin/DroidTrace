namespace DroidTrace.Core.Privilege;

/// <summary>
/// 统一抓取抽象：每种权限模式一个实现。Probe 决定能力集，BuildPlan 产出采集任务。
/// </summary>
public interface ICaptureProvider
{
    CaptureMode Mode { get; }

    /// <summary>探测当前连接下的最大能力集。</summary>
    Task<CaptureCapabilities> ProbeAsync(CancellationToken ct = default);

    /// <summary>根据能力集生成采集计划。</summary>
    CapturePlan BuildPlan(CaptureCapabilities capabilities);
}
