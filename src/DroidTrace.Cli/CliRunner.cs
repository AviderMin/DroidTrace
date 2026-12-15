using System.Text.Json;
using DroidTrace.Core.Capture;

namespace DroidTrace.Cli;

public abstract record CliCommand
{
    public sealed record Help : CliCommand;
    public sealed record Mcp : CliCommand;
    public sealed record Devices(bool Json) : CliCommand;
    public sealed record Info(string? Device, bool Json) : CliCommand;
    public sealed record Probe(string? Device, bool Json) : CliCommand;
    public sealed record Screenshot(string? Device, string? OutPath, bool Json) : CliCommand;
    public sealed record Capture(string? Device, int DurationSeconds, CapturePreset Preset, bool Redact, string? OutZipPath, bool Json) : CliCommand;
    public sealed record Shell(string? Device, string Command, bool Json) : CliCommand;
    public sealed record Perf(string? Device, int Samples, bool Json) : CliCommand;
    public sealed record SelectDevice(string Device, bool Json) : CliCommand;
    public sealed record AgentStatus(string? Device, bool Json) : CliCommand;
    public sealed record Tap(string? Device, int X, int Y, bool Json) : CliCommand;
    public sealed record DoubleTap(string? Device, int X, int Y, bool Json) : CliCommand;
    public sealed record LongPress(string? Device, int X, int Y, int DurationMs, bool Json) : CliCommand;
    public sealed record Swipe(string? Device, int X1, int Y1, int X2, int Y2, int DurationMs, bool Json) : CliCommand;
    public sealed record Scroll(string? Device, int X, int Y, double DeltaX, double DeltaY, bool Json) : CliCommand;
    public sealed record Key(string? Device, int KeyCode, bool Json) : CliCommand;
    public sealed record Text(string? Device, string Value, bool Json) : CliCommand;
    public sealed record DeviceAction(string? Device, string SubAction, bool Json) : CliCommand;
    public sealed record LaunchApp(string? Device, string Package, bool Json) : CliCommand;
    public sealed record StopApp(string? Device, string Package, bool Json) : CliCommand;
    public sealed record Packages(string? Device, string? Filter, bool All, bool Json) : CliCommand;
    public sealed record CurrentApp(string? Device, bool Json) : CliCommand;
    public sealed record UiTree(string? Device, bool Json) : CliCommand;
    public sealed record MirrorStatus(string? Device, bool Json) : CliCommand;
    public sealed record WirelessDiscover(bool Json) : CliCommand;
    public sealed record WirelessConnect(string Host, int Port, bool Json) : CliCommand;
    public sealed record WirelessDisconnect(string Host, int Port, bool Json) : CliCommand;
    public sealed record WirelessPair(string Host, int Port, string Code, bool Json) : CliCommand;
    public sealed record WirelessTcpIp(string? Device, int Port, bool Json) : CliCommand;
}

public static class CliParser
{
    public static CliCommand Parse(string[] args)
    {
        if (args.Length == 0)
            return new CliCommand.Help();

        var cmd = args[0].Trim().ToLowerInvariant();
        if (cmd is "-h" or "--help" or "help")
            return new CliCommand.Help();

        if (cmd == "mcp")
            return new CliCommand.Mcp();

        var json = args.Any(a => a is "--json" or "-j");

        return cmd switch
        {
            "devices" => new CliCommand.Devices(json),
            "info" => new CliCommand.Info(GetOpt(args, "--device", "-d"), json),
            "probe" => new CliCommand.Probe(GetOpt(args, "--device", "-d"), json),
            "screenshot" => new CliCommand.Screenshot(
                GetOpt(args, "--device", "-d"),
                GetOpt(args, "--out", "-o"),
                json),
            "capture" => ParseCapture(args, json),
            "shell" => ParseShell(args, json),
            "perf" => ParsePerf(args, json),
            "select-device" => ParseSelectDevice(args, json),
            "agent-status" => new CliCommand.AgentStatus(GetOpt(args, "--device", "-d"), json),
            "tap" => ParseTap(args, json),
            "double-tap" => ParseDoubleTap(args, json),
            "long-press" => ParseLongPress(args, json),
            "swipe" => ParseSwipe(args, json),
            "scroll" => ParseScroll(args, json),
            "key" => ParseKey(args, json),
            "text" => ParseText(args, json),
            "action" => ParseDeviceAction(args, json),
            "launch" => ParseLaunch(args, json),
            "stop-app" => ParseStopApp(args, json),
            "packages" => ParsePackages(args, json),
            "current-app" => new CliCommand.CurrentApp(GetOpt(args, "--device", "-d"), json),
            "ui-tree" => new CliCommand.UiTree(GetOpt(args, "--device", "-d"), json),
            "mirror-status" => new CliCommand.MirrorStatus(GetOpt(args, "--device", "-d"), json),
            "wireless" => ParseWireless(args, json),
            _ => throw new ArgumentException($"未知子命令：{args[0]}（运行 --help 查看可用命令）"),
        };
    }

    private static CliCommand.Capture ParseCapture(string[] args, bool json)
    {
        var device = GetOpt(args, "--device", "-d");
        var outZip = GetOpt(args, "--out", "-o");
        var durStr = GetOpt(args, "--duration", "-t");
        var duration = 10;
        if (durStr is not null && (!int.TryParse(durStr, out duration) || duration < 1))
            throw new ArgumentException($"无效的 --duration 秒数：{durStr}");

        var presetStr = GetOpt(args, "--preset", "-p")?.ToLowerInvariant();
        var preset = presetStr switch
        {
            null or "max" or "maxcapability" => CapturePreset.MaxCapability,
            "crash" or "appcrash" => CapturePreset.AppCrash,
            "system" or "systemdiagnosis" => CapturePreset.SystemDiagnosis,
            _ => throw new ArgumentException($"无效的 --preset 值：{presetStr}（可选 max | crash | system）"),
        };

        var redact = !args.Contains("--no-redact", StringComparer.OrdinalIgnoreCase);
        return new CliCommand.Capture(device, duration, preset, redact, outZip, json);
    }

    private static CliCommand.Shell ParseShell(string[] args, bool json)
    {
        var device = GetOpt(args, "--device", "-d");
        var explicitCmd = GetOpt(args, "--cmd", "-c");
        if (!string.IsNullOrWhiteSpace(explicitCmd))
            return new CliCommand.Shell(device, explicitCmd, json);

        var tokens = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] is "--json" or "-j")
                continue;
            if (args[i] is "--device" or "-d")
            {
                i++;
                continue;
            }
            tokens.Add(args[i]);
        }

        var joined = string.Join(' ', tokens);
        if (string.IsNullOrWhiteSpace(joined))
            throw new ArgumentException("shell 命令不能为空，例如：droidtrace shell \"getprop ro.build.version.release\"");
        return new CliCommand.Shell(device, joined, json);
    }

    private static CliCommand.Perf ParsePerf(string[] args, bool json)
    {
        var device = GetOpt(args, "--device", "-d");
        var samplesStr = GetOpt(args, "--samples", "-n") ?? GetOpt(args, "--samples", "-s");
        var samples = 1;
        if (samplesStr is not null && (!int.TryParse(samplesStr, out samples) || samples < 1))
            throw new ArgumentException($"无效的 --samples 次数：{samplesStr}");
        return new CliCommand.Perf(device, samples, json);
    }

    private static CliCommand.SelectDevice ParseSelectDevice(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        var dev = pos.FirstOrDefault() ?? GetOpt(args, "--device", "-d");
        if (string.IsNullOrWhiteSpace(dev))
            throw new ArgumentException("select-device 需要指定目标设备 transport_id 或序列号：droidtrace select-device <id>");
        return new CliCommand.SelectDevice(dev, json);
    }

    private static CliCommand.Tap ParseTap(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 2 || !int.TryParse(pos[0], out var x) || !int.TryParse(pos[1], out var y))
            throw new ArgumentException("tap 需要提供两个整数坐标：droidtrace tap <x> <y>");
        return new CliCommand.Tap(GetOpt(args, "--device", "-d"), x, y, json);
    }

    private static CliCommand.DoubleTap ParseDoubleTap(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 2 || !int.TryParse(pos[0], out var x) || !int.TryParse(pos[1], out var y))
            throw new ArgumentException("double-tap 需要提供两个整数坐标：droidtrace double-tap <x> <y>");
        return new CliCommand.DoubleTap(GetOpt(args, "--device", "-d"), x, y, json);
    }

    private static CliCommand.LongPress ParseLongPress(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 2 || !int.TryParse(pos[0], out var x) || !int.TryParse(pos[1], out var y))
            throw new ArgumentException("long-press 需要提供坐标：droidtrace long-press <x> <y> [ms]");
        var dur = pos.Count >= 3 && int.TryParse(pos[2], out var d) ? d : 650;
        return new CliCommand.LongPress(GetOpt(args, "--device", "-d"), x, y, dur, json);
    }

    private static CliCommand.Swipe ParseSwipe(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 4
            || !int.TryParse(pos[0], out var x1) || !int.TryParse(pos[1], out var y1)
            || !int.TryParse(pos[2], out var x2) || !int.TryParse(pos[3], out var y2))
        {
            throw new ArgumentException("swipe 需要提供起止坐标：droidtrace swipe <x1> <y1> <x2> <y2> [ms]");
        }
        var dur = pos.Count >= 5 && int.TryParse(pos[4], out var d) ? d : 300;
        return new CliCommand.Swipe(GetOpt(args, "--device", "-d"), x1, y1, x2, y2, dur, json);
    }

    private static CliCommand.Scroll ParseScroll(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 3
            || !int.TryParse(pos[0], out var x) || !int.TryParse(pos[1], out var y)
            || !double.TryParse(pos[2], System.Globalization.CultureInfo.InvariantCulture, out var dy))
        {
            throw new ArgumentException("scroll 需要提供坐标与滚动量：droidtrace scroll <x> <y> <deltaY> [deltaX]");
        }
        var dx = pos.Count >= 4 && double.TryParse(pos[3], System.Globalization.CultureInfo.InvariantCulture, out var parsedDx) ? parsedDx : 0;
        return new CliCommand.Scroll(GetOpt(args, "--device", "-d"), x, y, dx, dy, json);
    }

    private static CliCommand.Key ParseKey(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 1 || !int.TryParse(pos[0], out var kc))
            throw new ArgumentException("key 需要提供整数 Android KeyCode：droidtrace key <keycode>（如 3=HOME, 4=BACK）");
        return new CliCommand.Key(GetOpt(args, "--device", "-d"), kc, json);
    }

    private static CliCommand.Text ParseText(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        var joined = string.Join(' ', pos);
        if (string.IsNullOrEmpty(joined))
            throw new ArgumentException("text 不能为空：droidtrace text \"hello\"");
        return new CliCommand.Text(GetOpt(args, "--device", "-d"), joined, json);
    }

    private static CliCommand.DeviceAction ParseDeviceAction(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 1)
            throw new ArgumentException("action 需要提供动作名：home | back | recents | wake | sleep | rotate | expand_notifications | collapse_panels");
        return new CliCommand.DeviceAction(GetOpt(args, "--device", "-d"), pos[0], json);
    }

    private static CliCommand.LaunchApp ParseLaunch(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 1)
            throw new ArgumentException("launch 需要提供包名或组件名：droidtrace launch com.android.settings");
        return new CliCommand.LaunchApp(GetOpt(args, "--device", "-d"), pos[0], json);
    }

    private static CliCommand.StopApp ParseStopApp(string[] args, bool json)
    {
        var pos = ExtractPositionals(args, 1);
        if (pos.Count < 1)
            throw new ArgumentException("stop-app 需要提供包名：droidtrace stop-app com.example.app");
        return new CliCommand.StopApp(GetOpt(args, "--device", "-d"), pos[0], json);
    }

    private static CliCommand.Packages ParsePackages(string[] args, bool json)
    {
        var all = args.Any(a => a is "--all" or "-a");
        var pos = ExtractPositionals(args, 1).Where(p => p is not "--all" and not "-a").ToList();
        return new CliCommand.Packages(GetOpt(args, "--device", "-d"), pos.FirstOrDefault(), all, json);
    }

    private static CliCommand ParseWireless(string[] args, bool json)
    {
        if (args.Length < 2)
            throw new ArgumentException("wireless 子命令缺少操作：discover | connect | disconnect | pair | tcpip");

        var sub = args[1].Trim().ToLowerInvariant();
        var positionals = ExtractPositionals(args, startIndex: 2);

        return sub switch
        {
            "discover" => new CliCommand.WirelessDiscover(json),
            "connect" => ParseHostPort(positionals, "connect", (h, p) => new CliCommand.WirelessConnect(h, p, json)),
            "disconnect" => ParseHostPort(positionals, "disconnect", (h, p) => new CliCommand.WirelessDisconnect(h, p, json)),
            "pair" => ParsePair(positionals, json),
            "tcpip" => new CliCommand.WirelessTcpIp(
                GetOpt(args, "--device", "-d"),
                int.TryParse(GetOpt(args, "--port", "-p"), out var tp) ? tp : 5555,
                json),
            _ => throw new ArgumentException($"未知 wireless 操作：{sub}"),
        };
    }

    private static CliCommand ParseHostPort(List<string> pos, string op, Func<string, int, CliCommand> factory)
    {
        if (pos.Count == 0)
            throw new ArgumentException($"wireless {op} 需要提供 <host[:port]>。");
        var (host, port) = SplitHostPort(pos[0], pos.Count > 1 && int.TryParse(pos[1], out var p) ? p : 5555);
        if (port is < 1 or > 65535)
            throw new ArgumentException($"wireless {op} 端口非法：{port}（应在 1..65535）。");
        return factory(host, port);
    }

    private static CliCommand ParsePair(List<string> pos, bool json)
    {
        if (pos.Count < 2)
            throw new ArgumentException("wireless pair 需要提供 <host:port> <pairingCode>。");
        var (host, port) = SplitHostPort(pos[0], 0);
        if (port <= 0)
            throw new ArgumentException("wireless pair 必须提供明确的配对端口，例如 192.168.1.5:37123 123456。");
        if (port > 65535)
            throw new ArgumentException($"wireless pair 端口非法：{port}（应在 1..65535）。");
        if (!pos[1].All(char.IsDigit))
            throw new ArgumentException($"无线配对码应为纯数字：{pos[1]}");
        return new CliCommand.WirelessPair(host, port, pos[1], json);
    }

    private static (string Host, int Port) SplitHostPort(string raw, int defaultPort)
    {
        var lastColon = raw.LastIndexOf(':');
        if (lastColon > 0 && int.TryParse(raw[(lastColon + 1)..], out var port))
            return (raw[..lastColon].Trim('[', ']'), port);
        return (raw.Trim('[', ']'), defaultPort);
    }

    private static List<string> ExtractPositionals(string[] args, int startIndex)
    {
        var list = new List<string>();
        for (var i = startIndex; i < args.Length; i++)
        {
            if (args[i] is "--json" or "-j")
                continue;
            if (args[i] is "--device" or "-d" or "--port" or "-p")
            {
                i++;
                continue;
            }
            list.Add(args[i]);
        }
        return list;
    }

    private static string? GetOpt(string[] args, string longOpt, string shortOpt)
    {
        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i];
            // 支持 --opt=value
            if (a.StartsWith(longOpt + "=", StringComparison.Ordinal))
                return a[(longOpt.Length + 1)..];
            if (a == longOpt || a == shortOpt)
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    throw new ArgumentException($"选项 {a} 缺少取值。");
                return args[i + 1];
            }
        }
        return null;
    }
}

public static class CliRunner
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public const string HelpText = """
DroidTrace CLI & MCP Server — Android 系统级抓包与 AI 控制工具

用法:
  droidtrace mcp                                   启动标准 MCP stdio 服务器（供 AI 客户端接入）
  droidtrace devices [--json]                      列出在线设备与自动 ROOT(su) 探测状态
  droidtrace info [-d <id>] [--json]               查看并格式化设备完整基本信息
  droidtrace probe [-d <id>] [--json]              探测 ROOT 权限、可用能力集与采集计划
  droidtrace screenshot [-d <id>] [-o <png>]       截取设备屏幕 PNG 图片
  droidtrace capture [-d <id>] [-t <秒>]           执行诊断抓取并打包 ZIP
                     [-p max|crash|system]         [--no-redact] [-o <zip>] [--json]
  droidtrace shell [-d <id>] <command> [--json]    在设备上执行 ADB shell 命令
  droidtrace perf [-d <id>] [-n <次数>] [--json]   采样 FPS 帧率与 CPU / GPU / DDR 频率
  droidtrace select-device <id> [--json]           绑定 Agent 目标操控设备并同步桌面投屏
  droidtrace agent-status [-d <id>] [--json]       查看 Agent 目标机、控制状态、安全开关与审计日志
  droidtrace tap [-d <id>] <x> <y> [--json]        点按手机屏幕（桌面投屏活跃时直走 scrcpy）
  droidtrace double-tap [-d <id>] <x> <y> [--json] 双击手机屏幕
  droidtrace long-press [-d <id>] <x> <y> [ms]     长按手机屏幕
  droidtrace swipe [-d <id>] <x1> <y1> <x2> <y2> [ms] 滑动屏幕
  droidtrace scroll [-d <id>] <x> <y> <dy> [dx]    滚动屏幕（-1.0~1.0）
  droidtrace key [-d <id>] <keycode> [--json]      发送按键（3=HOME, 4=BACK, 66=ENTER）
  droidtrace text [-d <id>] <text> [--json]        输入文本（投屏活跃时支持中文粘贴）
  droidtrace action [-d <id>] <home|back|recents|wake|sleep|rotate|expand_notifications|collapse_panels>
  droidtrace launch [-d <id>] <pkg[/act]> [--json] 启动指定 Android 应用
  droidtrace stop-app [-d <id>] <pkg> [--json]     强停指定应用
  droidtrace packages [-d <id>] [filter] [--all]   列出已安装应用包名
  droidtrace current-app [-d <id>] [--json]        查询当前前台应用与屏幕分辨率
  droidtrace ui-tree [-d <id>] [--json]            导出当前页面 UI 控件树与中心坐标
  droidtrace mirror-status [-d <id>] [--json]      查看桌面端实时投屏与 Agent 接入状态
  droidtrace wireless discover [--json]            局域网 mDNS 发现无线调试设备
  droidtrace wireless connect <ip[:port]>          直连无线 ADB
  droidtrace wireless disconnect <ip[:port]>       断开无线 ADB
  droidtrace wireless pair <ip:port> <code>        Android 11+ 无线调试配对
  droidtrace wireless tcpip [-d <id>] [-p 5555]    将 USB 设备转为无线调试
""";

    public static async Task<int> ExecuteAsync(
        string[] args,
        IDroidTraceEngine engine,
        TextReader input,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken ct = default)
    {
        var wantsJson = args.Any(a => a is "--json" or "-j");

        CliCommand command;
        try
        {
            command = CliParser.Parse(args);
        }
        catch (Exception ex)
        {
            if (wantsJson)
                await stdout.WriteLineAsync(JsonSerializer.Serialize(new { error = new { message = ex.Message } }, PrettyJson)).ConfigureAwait(false);
            else
                await stderr.WriteLineAsync($"参数错误：{ex.Message}").ConfigureAwait(false);
            return 2;
        }

        try
        {
            switch (command)
            {
                case CliCommand.Help:
                    await stdout.WriteLineAsync(HelpText).ConfigureAwait(false);
                    return 0;

                case CliCommand.Mcp:
                    await new McpServer(engine).RunAsync(input, stdout, ct).ConfigureAwait(false);
                    return 0;

                case CliCommand.Devices c:
                {
                    var list = await engine.ListDevicesAsync(ct).ConfigureAwait(false);
                    if (c.Json)
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(list, PrettyJson)).ConfigureAwait(false);
                    else if (list.Count == 0)
                        await stdout.WriteLineAsync("未检测到 Android 设备。").ConfigureAwait(false);
                    else
                    {
                        foreach (var d in list)
                            await stdout.WriteLineAsync($"tid={d.TransportId}\t{d.State}\t{d.TransportType}\t{d.Model ?? "—"}\tAndroid {d.AndroidVersion ?? "—"}\tROOT={d.RootStatus}\t{d.Serial}").ConfigureAwait(false);
                    }
                    return 0;
                }

                case CliCommand.Info c:
                {
                    var info = await engine.GetDeviceInfoAsync(c.Device, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json
                        ? JsonSerializer.Serialize(info, PrettyJson)
                        : info.FormattedSummary).ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Probe c:
                {
                    var probe = await engine.ProbeDeviceAsync(c.Device, ct).ConfigureAwait(false);
                    if (c.Json)
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(probe, PrettyJson)).ConfigureAwait(false);
                    else
                        await stdout.WriteLineAsync($"Mode={probe.CaptureMode} ROOT={probe.RootStatus} ({probe.RootDetail})\nJobs: {string.Join(", ", probe.PlannedJobs)}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Screenshot c:
                {
                    var shot = await engine.TakeScreenshotAsync(c.Device, c.OutPath, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json
                        ? JsonSerializer.Serialize(shot, PrettyJson)
                        : $"截图已保存：{shot.FilePath} ({shot.Bytes} B)").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Capture c:
                {
                    var cap = await engine.CaptureBugreportAsync(c.Device, c.DurationSeconds, c.Preset, c.Redact, c.OutZipPath, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json
                        ? JsonSerializer.Serialize(cap, PrettyJson)
                        : $"诊断包已生成：{cap.ZipPath} ({cap.ZipSizeBytes} B, 模式={cap.CaptureMode}, 任务={cap.Jobs.Count})").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Shell c:
                {
                    var sh = await engine.RunShellAsync(c.Device, c.Command, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json
                        ? JsonSerializer.Serialize(sh, PrettyJson)
                        : sh.Output).ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Perf c:
                {
                    var perf = await engine.GetPerfSnapshotAsync(c.Device, c.Samples, 1, ct).ConfigureAwait(false);
                    if (c.Json)
                    {
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(perf, PrettyJson)).ConfigureAwait(false);
                    }
                    else
                    {
                        var st = perf.Stats;
                        var mode = perf.UsingRoot ? "ROOT" : "ADB";
                        await stdout.WriteLineAsync($"设备：{perf.Serial} (tid={perf.TransportId}) · 模式={mode} · 采样={perf.SampleCount}").ConfigureAwait(false);
                        await stdout.WriteLineAsync(st.AvgFps.HasValue
                            ? $"FPS：均值 {st.AvgFps:F1} / 最低 {st.MinFps:F1} / 最高 {st.MaxFps:F1}"
                            : "FPS：—").ConfigureAwait(false);
                        if (st.CpuClusters.Count > 0)
                            await stdout.WriteLineAsync($"CPU：{string.Join(" | ", st.CpuClusters.Select(cl => $"{cl.Label} 均值{cl.AvgMhz}/峰值{cl.PeakMhz}/{cl.MaxMhz} MHz"))}").ConfigureAwait(false);
                        await stdout.WriteLineAsync(st.AvgGpuMhz.HasValue
                            ? $"GPU：均值 {st.AvgGpuMhz} MHz / 峰值 {st.PeakGpuMhz} MHz"
                            : "GPU：—").ConfigureAwait(false);
                        await stdout.WriteLineAsync(st.AvgDdr.HasValue
                            ? $"DDR：均值 {st.AvgDdr:0.#} {st.DdrUnit ?? string.Empty} / 峰值 {st.PeakDdr:0.#} {st.DdrUnit ?? string.Empty}".TrimEnd()
                            : "DDR：—").ConfigureAwait(false);
                    }
                    return 0;
                }

                case CliCommand.SelectDevice c:
                {
                    var r = await engine.SelectDeviceAsync(c.Device, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : r.Message).ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.AgentStatus c:
                {
                    var st = await engine.GetAgentStatusAsync(c.Device, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json
                        ? JsonSerializer.Serialize(st, PrettyJson)
                        : $"Desktop={st.DesktopRunning} State={st.AgentState} Enabled={st.AgentControlEnabled} Shell={st.AllowAgentShell} Target={st.TargetModel ?? "none"}(tid={st.TargetTransportId?.ToString() ?? "-"}) Locked={st.TargetLocked}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Tap c:
                {
                    var r = await engine.TapAsync(c.Device, c.X, c.Y, null, null, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"tap({c.X},{c.Y}) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.DoubleTap c:
                {
                    var r = await engine.DoubleTapAsync(c.Device, c.X, c.Y, null, null, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"double_tap({c.X},{c.Y}) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.LongPress c:
                {
                    var r = await engine.LongPressAsync(c.Device, c.X, c.Y, c.DurationMs, null, null, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"long_press({c.X},{c.Y}, {c.DurationMs}ms) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Swipe c:
                {
                    var r = await engine.SwipeAsync(c.Device, c.X1, c.Y1, c.X2, c.Y2, c.DurationMs, null, null, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"swipe({c.X1},{c.Y1}->{c.X2},{c.Y2}, {c.DurationMs}ms) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Scroll c:
                {
                    var r = await engine.ScrollAsync(c.Device, c.X, c.Y, c.DeltaX, c.DeltaY, null, null, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"scroll({c.X},{c.Y}, dy={c.DeltaY}) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Key c:
                {
                    var r = await engine.KeyEventAsync(c.Device, c.KeyCode, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"key({c.KeyCode}) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Text c:
                {
                    var r = await engine.InputTextAsync(c.Device, c.Value, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"text(\"{c.Value}\") via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.DeviceAction c:
                {
                    var r = await engine.DeviceActionAsync(c.Device, c.SubAction, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"action({c.SubAction}) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.LaunchApp c:
                {
                    var r = await engine.LaunchAppAsync(c.Device, c.Package, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"launch({c.Package}) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.StopApp c:
                {
                    var r = await engine.StopAppAsync(c.Device, c.Package, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"stop({c.Package}) via {r.Transport}").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.Packages c:
                {
                    var r = await engine.ListPackagesAsync(c.Device, c.Filter, !c.All, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : JsonSerializer.Serialize(r.Data, PrettyJson)).ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.CurrentApp c:
                {
                    var r = await engine.GetCurrentAppAsync(c.Device, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(JsonSerializer.Serialize(r, PrettyJson)).ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.UiTree c:
                {
                    var tree = await engine.GetUiTreeAsync(c.Device, ct).ConfigureAwait(false);
                    if (c.Json)
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(tree, PrettyJson)).ConfigureAwait(false);
                    else
                    {
                        await stdout.WriteLineAsync($"设备 {tree.Serial} ({tree.ScreenWidth}x{tree.ScreenHeight}) · 可交互/语义节点 {tree.NodeCount} 个:").ConfigureAwait(false);
                        foreach (var n in tree.Nodes)
                            await stdout.WriteLineAsync($"  ({n.CenterX},{n.CenterY}) [{n.ClassName}] click={n.Clickable} text=\"{n.Text ?? ""}\" desc=\"{n.ContentDesc ?? ""}\" id={n.ResourceId ?? ""}").ConfigureAwait(false);
                    }
                    return 0;
                }

                case CliCommand.MirrorStatus c:
                {
                    var st = await engine.GetMirrorStatusAsync(c.Device, ct).ConfigureAwait(false);
                    if (c.Json)
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(st, PrettyJson)).ConfigureAwait(false);
                    else
                        await stdout.WriteLineAsync($"DesktopRunning={st.DesktopRunning} Streaming={st.IsStreaming} HW={st.IsHardware} Control={st.HasControl} AgentEnabled={st.AgentControlEnabled} {st.Width}x{st.Height} {st.Fps:F1}fps").ConfigureAwait(false);
                    return 0;
                }

                case CliCommand.WirelessDiscover c:
                {
                    var list = await engine.DiscoverWirelessAsync(ct).ConfigureAwait(false);
                    if (c.Json)
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(list, PrettyJson)).ConfigureAwait(false);
                    else if (list.Count == 0)
                        await stdout.WriteLineAsync("未发现无线调试 mDNS 服务。").ConfigureAwait(false);
                    else
                    {
                        foreach (var s in list)
                            await stdout.WriteLineAsync($"{s.Name}\t{s.Type}\t{s.Ip}:{s.Port}").ConfigureAwait(false);
                    }
                    return 0;
                }

                case CliCommand.WirelessConnect c:
                {
                    var r = await engine.ConnectWirelessAsync(c.Host, c.Port, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"{r.Status}: {r.Message}").ConfigureAwait(false);
                    return r.IsSuccess ? 0 : 1;
                }

                case CliCommand.WirelessDisconnect c:
                {
                    var r = await engine.DisconnectWirelessAsync(c.Host, c.Port, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"{r.Status}: {r.Message}").ConfigureAwait(false);
                    return r.IsSuccess ? 0 : 1;
                }

                case CliCommand.WirelessPair c:
                {
                    var r = await engine.PairWirelessAsync(c.Host, c.Port, c.Code, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json ? JsonSerializer.Serialize(r, PrettyJson) : $"{(r.Success ? "Success" : "Failed")}: {r.Message}").ConfigureAwait(false);
                    return r.Success ? 0 : 1;
                }

                case CliCommand.WirelessTcpIp c:
                {
                    var r = await engine.EnableTcpIpAsync(c.Device, c.Port, ct).ConfigureAwait(false);
                    await stdout.WriteLineAsync(c.Json
                        ? JsonSerializer.Serialize(r, PrettyJson)
                        : $"{r.Result.Status}: {r.Result.Message} (ip={r.DeviceIp ?? "unknown"})").ConfigureAwait(false);
                    return r.Result.IsSuccess ? 0 : 1;
                }

                default:
                    return 1;
            }
        }
        catch (Exception ex)
        {
            if (wantsJson)
                await stdout.WriteLineAsync(JsonSerializer.Serialize(new { error = new { message = ex.Message } }, PrettyJson)).ConfigureAwait(false);
            else
                await stderr.WriteLineAsync($"执行失败：{ex.Message}").ConfigureAwait(false);
            return 1;
        }
    }
}
