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
