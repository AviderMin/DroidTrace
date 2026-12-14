namespace DroidTrace.Core.Capture;

/// <summary>单个采集任务的执行状态。</summary>
public enum JobStatus
{
    Succeeded,
    Failed,
    Skipped,
    Empty,
}

/// <summary>采集任务结构化执行结果，写入 manifest.json 与 summary.md 状态表。</summary>
public sealed record JobResult(
    string JobId,
    JobStatus Status,
    long BytesWritten,
    long DurationMs,
    string? ErrorMessage);
