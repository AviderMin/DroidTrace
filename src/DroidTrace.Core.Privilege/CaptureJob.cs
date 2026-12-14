namespace DroidTrace.Core.Privilege;

/// <summary>采集产物类别。</summary>
public enum CaptureKind
{
    LogcatAll,
    LogcatCrash,
    KernelLog,
    SelinuxAvc,
    Props,
    DumpsysSummary,
    Anr,
    Tombstones,
    Dropbox,
    Bugreport,
    PerfMetrics,
    Other,
}

/// <summary>产物后处理过滤器（由采集层在落盘时应用）。</summary>
public enum CaptureFilter
{
    None,
    Crash,
    SelinuxAvc,
}

/// <summary>采集数据来源。</summary>
public abstract record CaptureSource;

/// <summary>exec-out 二进制命令（推荐，避免 \r\n 污染；设备端实际服务为 exec:）。</summary>
public sealed record ExecOutCommand(string Command) : CaptureSource;

/// <summary>shell 文本命令（多命令用 ; 连接）。</summary>
public sealed record ShellCommand(string Command) : CaptureSource;

/// <summary>
/// Root 专属目录整包拉取：exec-out 执行 `su -c "cd {DeviceDir} && tar -cf - ."` 流式输出，
/// PC 端用 System.Formats.Tar.TarReader 解包到工作目录的 ExtractDir 下。
/// </summary>
public sealed record TarExtractCommand(string DeviceDir, string ExtractDir) : CaptureSource;

/// <summary>经 Shizuku Companion 桥接的 RPC 调用。</summary>
public sealed record ShizukuCall(string Method, IReadOnlyDictionary<string, string>? Args = null) : CaptureSource;

/// <summary>持续按秒采样的帧率与频率（FPS / CPU / GPU / DDR）流。</summary>
public sealed record PerfStreamCommand(bool UseRoot, int IntervalSeconds = 1) : CaptureSource;

/// <summary>单个采集任务：产出到 RelativePath，来源为 Source。</summary>
public sealed record CaptureJob(
    string Id,
    CaptureKind Kind,
    string RelativePath,
    CaptureSource Source,
    CaptureFilter Filter = CaptureFilter.None);

/// <summary>一次抓取的计划（若干采集任务），供 Core.Capture 执行落盘。</summary>
public sealed record CapturePlan(IReadOnlyList<CaptureJob> Jobs);
