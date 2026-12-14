namespace DroidTrace.Core.Capture;

/// <summary>单条结构化日志。</summary>
public sealed record LogEntry(
    DateTimeOffset Timestamp,
    int Pid,
    int Tid,
    string Level,
    string Tag,
    string Message,
    string Raw);
