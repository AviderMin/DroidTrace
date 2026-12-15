using System.Text.RegularExpressions;

namespace DroidTrace.Core.Scrcpy;

/// <summary>投屏/录屏参数，默认 1080p 平衡画质与包体体积。</summary>
public sealed record ScrcpyOptions
{
    public int MaxSize { get; init; } = 1080;
    public int VideoBitRate { get; init; } = 8_000_000;
    public int MaxFps { get; init; } = 60;
    public string VideoCodec { get; init; } = "h264";
    public bool Audio { get; init; }
    public bool Control { get; init; } = true;
    public bool NoDisplay { get; init; }
    /// <summary>可选 31-bit 会话 ID（非空时监听 <c>localabstract:scrcpy_{Scid:x8}</c>，避免多会话/残留进程抢占 socket）。</summary>
    public uint? Scid { get; init; }
    /// <summary>可选编码器扩展参数，如 <c>i-frame-interval=1</c>。</summary>
    public string? VideoCodecOptions { get; init; }

    /// <summary>720p 省流预设。</summary>
    public static ScrcpyOptions Balanced720 { get; } = new() { MaxSize = 720, VideoBitRate = 4_000_000, MaxFps = 30 };

    /// <summary>原生分辨率低延迟 60fps 实时投屏预设（推荐桌面左侧投屏，与设备物理分辨率 1:1 对齐）。</summary>
    public static ScrcpyOptions LiveMirror { get; } = new() { MaxSize = 0, VideoBitRate = 8_000_000, MaxFps = 60 };

    /// <summary>1080p 清晰预设。</summary>
    public static ScrcpyOptions Crisp1080 { get; } = new() { MaxSize = 1080, VideoBitRate = 8_000_000, MaxFps = 60 };
}

/// <summary>构造 scrcpy-server 的启动参数与完整启动命令。</summary>
public static class ScrcpyArgs
{
    /// <summary>与随附 scrcpy-server 二进制对应的协议版本。</summary>
    public const string ServerVersion = "5.1";

    public const string RemoteServerPath = "/data/local/tmp/scrcpy-server";
    public const string ServerMainClass = "com.genymobile.scrcpy.Server";

    /// <summary>VideoCodec 会拼入设备端命令，仅允许安全字符，防止命令注入。</summary>
    private const string VideoCodecPattern = "^[A-Za-z0-9._-]+$";
    private const string CodecOptionsPattern = "^[A-Za-z0-9.,:=_-]+$";

    /// <summary>返回设备端 abstract socket 名称。</summary>
    public static string GetSocketServiceName(ScrcpyOptions options)
        => options.Scid is { } id ? $"localabstract:scrcpy_{(id & 0x7FFF_FFFFu):x8}" : "localabstract:scrcpy";

    /// <summary>构造 scrcpy 5.x 服务器参数（key=value 形式）。</summary>
    public static IReadOnlyList<string> BuildServerArgs(ScrcpyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Regex.IsMatch(options.VideoCodec ?? string.Empty, VideoCodecPattern))
            throw new ArgumentException(
                $"非法的 VideoCodec：'{options.VideoCodec}'，仅允许字母、数字、'.'、'_'、'-'。", nameof(options));

        var list = new List<string>
        {
            "log_level=info",
            $"max_size={options.MaxSize}",
            $"video_bit_rate={options.VideoBitRate}",
            $"max_fps={options.MaxFps}",
            $"video_codec={options.VideoCodec}",
            $"audio={(options.Audio ? "true" : "false")}",
            $"control={(options.Control ? "true" : "false")}",
            "tunnel_forward=true",
            "cleanup=true",
        };
        if (options.Scid is { } scid)
            list.Add($"scid={(scid & 0x7FFF_FFFFu):x8}");
        if (!string.IsNullOrWhiteSpace(options.VideoCodecOptions))
        {
            if (!Regex.IsMatch(options.VideoCodecOptions, CodecOptionsPattern))
                throw new ArgumentException("VideoCodecOptions 含非法字符。", nameof(options));
            list.Add($"video_codec_options={options.VideoCodecOptions}");
        }
        return list;
    }

    /// <summary>构造设备端完整启动命令：CLASSPATH=... app_process / com.genymobile.scrcpy.Server 5.1 ...</summary>
    public static string BuildLaunchCommand(ScrcpyOptions options)
    {
        var args = string.Join(' ', BuildServerArgs(options));
        return $"CLASSPATH={RemoteServerPath} app_process / {ServerMainClass} {ServerVersion} {args}";
    }
}
