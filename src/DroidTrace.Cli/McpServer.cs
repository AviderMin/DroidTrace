using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DroidTrace.Core.Capture;

namespace DroidTrace.Cli;

/// <summary>
/// 标准 Model Context Protocol (MCP) stdio JSON-RPC 2.0 服务端。
/// 严格只向 stdout 输出单行 JSON-RPC 帧；诊断日志如有需要仅写 stderr。
/// </summary>
public sealed class McpServer
{
    public const string ProtocolVersion = "2024-11-05";

    private static readonly JsonSerializerOptions FrameJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions ContentJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IDroidTraceEngine _engine;

    public McpServer(IDroidTraceEngine engine) => _engine = engine;

    public static IReadOnlyList<McpToolDefinition> ToolDefinitions { get; } =
    [
        new(
            "list_devices",
            "列出所有已通过 USB 或无线 ADB 连接的 Android 设备（含 transport_id、型号、Android 版本与自动探测的 ROOT 状态）。",
            ObjSchema(new Dictionary<string, object>())),
        new(
            "select_device",
            "选择并绑定 Agent 当前要操控的目标 Android 设备（多机环境下必选；桌面端运行时同步高亮设备卡片并切换左侧实时投屏，若用户已专属锁定其他机子则安全拒绝）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("目标设备的 transport_id（数字）或序列号。"),
            }, required: ["device"])),
        new(
            "get_agent_status",
            "查询当前 Agent 接入状态：桌面端是否运行、是否允许 Agent 介入、是否允许 ADB Shell、当前绑定的目标机与锁定状态、在线设备清单及最近操作审计记录。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：指定查询哪台设备的投屏详情。"),
            })),
        new(
            "get_device_info",
            "获取指定 Android 设备的完整基本信息（机型、品牌、代号、Android/SDK 版本、Build ID、序列号、链路与 ROOT 状态）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id（数字）或设备序列号。仅一台在线设备时可省略。"),
            })),
        new(
            "probe_device",
            "对目标设备尝试 su 探测 ROOT 权限，探测可用采集能力及完整采集任务清单。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
            })),
        new(
            "take_screenshot",
            "通过 ADB exec-out 截取目标 Android 设备当前屏幕 PNG 图片并返回文件路径与字节大小。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["outPath"] = StrProp("可选：输出 PNG 文件路径；省略则自动写入本地导出目录。"),
            })),
        new(
            "get_screen",
            "截取 Android 设备当前屏幕并直接返回 PNG 图片（base64 image content），供 Agent 观察手机画面。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
            })),
        new(
            "capture_bugreport",
            "按指定时长与预设采集 Android 设备诊断日志/堆栈/快照并打包为标准化 ZIP（含 summary.md 与 manifest.json）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["durationSeconds"] = IntProp("抓取持续秒数（1~600，默认 10 秒）。", 10),
                ["preset"] = StrProp("采集预设：max（全量，默认）、crash（应用闪退精简）、system（内核/底层排查）。"),
                ["redact"] = BoolProp("是否自动脱敏序列号、手机号、公网 IP 与 Token（默认 true）。", true),
                ["outZipPath"] = StrProp("可选：输出 ZIP 文件路径。"),
            })),
        new(
            "run_adb_shell",
            "在目标 Android 设备上执行受安全护栏保护的 ADB shell 命令（内置拦截破坏分区/删除根目录/刷机重启/卸载核心系统包/未授权 su 提权；桌面端运行时实时标注状态并写入审计日志）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号（省略时使用当前绑定目标机）。"),
                ["command"] = StrProp("要执行的 shell 命令（例如 getprop ro.build.fingerprint 或 dumpsys activity top）。"),
            }, required: ["command"])),
        new(
            "tap",
            "在手机屏幕上点按指定坐标（桌面端投屏运行时直接走 scrcpy 毫秒级控制并实时显示 Agent 轨迹）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["x"] = IntProp("横坐标像素。"),
                ["y"] = IntProp("纵坐标像素。"),
                ["coordWidth"] = IntProp("可选：坐标系参考宽度（默认与 get_screen / 投屏分辨率一致）。"),
                ["coordHeight"] = IntProp("可选：坐标系参考高度。"),
            }, required: ["x", "y"])),
        new(
            "double_tap",
            "在手机屏幕上双击指定坐标。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["x"] = IntProp("横坐标像素。"),
                ["y"] = IntProp("纵坐标像素。"),
                ["coordWidth"] = IntProp("可选：坐标系参考宽度。"),
                ["coordHeight"] = IntProp("可选：坐标系参考高度。"),
            }, required: ["x", "y"])),
        new(
            "long_press",
            "在手机屏幕上长按指定坐标（用于唤起菜单、拖拽或选择）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["x"] = IntProp("横坐标像素。"),
                ["y"] = IntProp("纵坐标像素。"),
                ["durationMs"] = IntProp("长按持续时间毫秒（200~5000，默认 650）。", 650),
                ["coordWidth"] = IntProp("可选：坐标系参考宽度。"),
                ["coordHeight"] = IntProp("可选：坐标系参考高度。"),
            }, required: ["x", "y"])),
        new(
            "swipe",
            "在手机屏幕上从起点滑动到终点（像素），可指定持续时间（毫秒），用于滚动/拖拽。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["x1"] = IntProp("起点 X。"),
                ["y1"] = IntProp("起点 Y。"),
                ["x2"] = IntProp("终点 X。"),
                ["y2"] = IntProp("终点 Y。"),
                ["durationMs"] = IntProp("滑动持续时间毫秒（默认 300）。", 300),
                ["coordWidth"] = IntProp("可选：坐标系参考宽度。"),
                ["coordHeight"] = IntProp("可选：坐标系参考高度。"),
            }, required: ["x1", "y1", "x2", "y2"])),
        new(
            "scroll",
            "在手机屏幕指定位置执行平滑滚动（deltaY > 0 向上滚，deltaY < 0 向下滚，范围 -1.0~1.0）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["x"] = IntProp("滚动中心 X。"),
                ["y"] = IntProp("滚动中心 Y。"),
                ["deltaX"] = NumProp("水平滚动量（-1.0~1.0，默认 0）。", 0),
                ["deltaY"] = NumProp("垂直滚动量（-1.0~1.0，正数向上、负数向下，默认 -0.5）。", -0.5),
                ["coordWidth"] = IntProp("可选：坐标系参考宽度。"),
                ["coordHeight"] = IntProp("可选：坐标系参考高度。"),
            }, required: ["x", "y"])),
        new(
            "input_text",
            "向当前聚焦的输入框注入文本（桌面端投屏活跃时通过 scrcpy 支持中英文及任意 Unicode 自动粘贴）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["text"] = StrProp("要输入的文本。"),
            }, required: ["text"])),
        new(
            "key_event",
            "发送 Android 按键事件（如 3=HOME、4=BACK、26=POWER、66=ENTER、67=DEL、187=APP_SWITCH）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["keyCode"] = IntProp("Android KeyEvent 键码。"),
            }, required: ["keyCode"])),
        new(
            "device_action",
            "执行常用系统级操作：home（主页）、back（返回/亮屏）、recents（最近任务）、wake（亮屏）、sleep（息屏）、rotate（旋转屏幕）、expand_notifications（展开通知栏）、collapse_panels（收起面板）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["action"] = StrProp("系统动作名：home | back | recents | wake | sleep | rotate | expand_notifications | collapse_panels。"),
            }, required: ["action"])),
        new(
            "launch_app",
            "按 Android 包名（如 com.android.settings）或完整组件名（pkg/activity）直接启动目标应用。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["package"] = StrProp("应用包名或 package/activity 组件名。"),
            }, required: ["package"])),
        new(
            "stop_app",
            "强制停止指定包名的 Android 应用（am force-stop）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["package"] = StrProp("要强停的应用包名。"),
            }, required: ["package"])),
        new(
            "list_packages",
            "列出设备已安装的应用包名（默认仅列出第三方应用，可按关键词筛选）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["filter"] = StrProp("可选：包名关键词过滤（不区分大小写）。"),
                ["thirdPartyOnly"] = BoolProp("是否仅列出第三方应用（默认 true）。", true),
            })),
        new(
            "get_current_app",
            "查询目标设备当前前台应用包名、Activity 以及屏幕分辨率信息。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
            })),
        new(
            "get_ui_tree",
            "读取当前手机界面的结构化 UI 控件树（含文本、描述、resource-id、可点击状态与精确中心点坐标 centerX/centerY），供 Agent 精准定位目标元素。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
            })),
        new(
            "get_mirror_status",
            "查询桌面端实时投屏状态（是否硬解串流、分辨率、FPS、是否允许 Agent 介入操控）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
            })),
        new(
            "get_perf_snapshot",
            "采集目标 Android 设备的实时帧率 (FPS) 与 CPU / GPU / DDR 频率快照（支持连续 N 次 1Hz 采样与均值/峰值统计）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：transport_id 或设备序列号。"),
                ["samples"] = IntProp("连续采样次数（1~30，默认 1 次，约 1 次/秒）。", 1),
            })),
        new(
            "wireless_discover",
            "扫描局域网内正在广播的 Android 无线调试 mDNS 服务（连接端口与配对端口）。",
            ObjSchema(new Dictionary<string, object>())),
        new(
            "wireless_connect",
            "通过 TCP/IP 直连无线 ADB 设备（host:port）。",
            ObjSchema(new Dictionary<string, object>
            {
                ["host"] = StrProp("设备局域网 IP 地址。"),
                ["port"] = IntProp("ADB 调试端口（默认 5555）。", 5555),
            }, required: ["host"])),
        new(
            "wireless_disconnect",
            "断开指定无线 ADB 连接。",
            ObjSchema(new Dictionary<string, object>
            {
                ["host"] = StrProp("设备 IP 地址。"),
                ["port"] = IntProp("ADB 调试端口（默认 5555）。", 5555),
            }, required: ["host"])),
        new(
            "wireless_pair",
            "使用 Android 11+ 无线调试配对码进行首次配对。",
            ObjSchema(new Dictionary<string, object>
            {
                ["host"] = StrProp("设备 IP 地址。"),
                ["port"] = IntProp("手机「使用配对码配对设备」弹窗中显示的端口。"),
                ["code"] = StrProp("手机显示的 6 位无线配对码。"),
            }, required: ["host", "port", "code"])),
        new(
            "enable_tcpip",
            "将已通过 USB 连接的设备开启无线 tcpip 端口并尝试自动连接无线链路。",
            ObjSchema(new Dictionary<string, object>
            {
                ["device"] = StrProp("可选：USB 设备的 transport_id 或序列号。"),
                ["port"] = IntProp("监听端口（默认 5555）。", 5555),
            })),
    ];

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var response = await ProcessLineAsync(line, ct).ConfigureAwait(false);
            if (response is not null)
            {
                await output.WriteLineAsync(response).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
        }
    }

    public async Task<string?> ProcessLineAsync(string rawLine, CancellationToken ct = default)
    {
        var cleaned = rawLine.TrimStart('\uFEFF').Trim();
        if (string.IsNullOrEmpty(cleaned))
            return null;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(cleaned);
        }
        catch (Exception ex)
        {
            return SerializeError(null, -32700, $"Parse error: {ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            // JSON-RPC 批量请求：数组逐元素处理，聚合所有非空响应。
            if (root.ValueKind == JsonValueKind.Array)
            {
                var responses = new List<string>();
                foreach (var item in root.EnumerateArray())
                {
                    var r = await ProcessElementAsync(item, ct).ConfigureAwait(false);
                    if (r is not null)
                        responses.Add(r);
                }
                return responses.Count == 0 ? null : "[" + string.Join(",", responses) + "]";
            }

            if (root.ValueKind != JsonValueKind.Object)
                return SerializeError(null, -32600, "Invalid Request: expected JSON object or array.");

            return await ProcessElementAsync(root, ct).ConfigureAwait(false);
        }
    }

    private async Task<string?> ProcessElementAsync(JsonElement root, CancellationToken ct)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return SerializeError(null, -32600, "Invalid Request: expected JSON object.");

        JsonElement? idElem = root.TryGetProperty("id", out var idProp) && idProp.ValueKind != JsonValueKind.Undefined
            ? idProp.Clone()
            : null;

        if (!root.TryGetProperty("method", out var methodProp) || methodProp.ValueKind != JsonValueKind.String)
            return SerializeError(idElem, -32600, "Invalid Request: missing method.");

        var method = methodProp.GetString()!;
        var hasParams = root.TryGetProperty("params", out var @params);

        // 通知类消息（无 id 或 id 为 null 且方法为 notifications/*）不回包
        if (idElem is null || (idElem.Value.ValueKind == JsonValueKind.Null && method.StartsWith("notifications/", StringComparison.Ordinal)))
            return null;

        try
        {
            return method switch
            {
                "initialize" => SerializeResult(idElem, new
                {
                    protocolVersion = ProtocolVersion,
                    capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "droidtrace", version = "1.0.0" },
                    instructions = "DroidTrace MCP 服务器：支持多机目标选择（list_devices -> select_device -> get_agent_status）、完整 Phone-Use（get_screen / get_ui_tree / get_current_app / tap / double_tap / long_press / swipe / scroll / input_text / device_action / launch_app / stop_app / list_packages）、安全受控 ADB Shell 与系统级诊断抓包。",
                }),
                "ping" => SerializeResult(idElem, new { }),
                "resources/list" => SerializeResult(idElem, new { resources = Array.Empty<object>() }),
                "prompts/list" => SerializeResult(idElem, new { prompts = Array.Empty<object>() }),
                "tools/list" => SerializeResult(idElem, new { tools = ToolDefinitions }),
                "tools/call" => await HandleToolCallAsync(idElem, hasParams ? @params : default, ct).ConfigureAwait(false),
                _ => SerializeError(idElem, -32601, $"Method not found: {method}"),
            };
        }
        catch (Exception ex)
        {
            return SerializeError(idElem, -32603, ex.Message);
        }
    }

    private async Task<string> HandleToolCallAsync(JsonElement? id, JsonElement @params, CancellationToken ct)
    {
        if (@params.ValueKind != JsonValueKind.Object
            || !@params.TryGetProperty("name", out var nameProp)
            || nameProp.ValueKind != JsonValueKind.String)
        {
            return SerializeError(id, -32602, "Invalid params: missing tool name.");
        }

        var name = nameProp.GetString()!;
        var args = @params.TryGetProperty("arguments", out var argsProp) && argsProp.ValueKind == JsonValueKind.Object
            ? argsProp
            : default;

        if (!ToolDefinitions.Any(t => t.Name == name))
            return SerializeError(id, -32602, $"Unknown tool: {name}");

        if (name == "get_screen")
        {
            try
            {
                var png = await _engine.GetScreenPngAsync(GetStr(args, "device"), ct).ConfigureAwait(false);
                return SerializeResult(id, new
                {
                    content = new object[]
                    {
                        new { type = "image", data = Convert.ToBase64String(png), mimeType = "image/png" },
                    },
                    isError = false,
                });
            }
            catch (Exception ex)
            {
                return SerializeResult(id, new
                {
                    content = new object[] { new { type = "text", text = ex.Message } },
                    isError = true,
                });
            }
        }

        try
        {
            object result = name switch
            {
                "list_devices" => await _engine.ListDevicesAsync(ct).ConfigureAwait(false),
                "select_device" => await _engine.SelectDeviceAsync(RequireStr(args, "device"), ct).ConfigureAwait(false),
                "get_agent_status" => await _engine.GetAgentStatusAsync(GetStr(args, "device"), ct).ConfigureAwait(false),
                "get_device_info" => await _engine.GetDeviceInfoAsync(GetStr(args, "device"), ct).ConfigureAwait(false),
                "probe_device" => await _engine.ProbeDeviceAsync(GetStr(args, "device"), ct).ConfigureAwait(false),
                "take_screenshot" => await _engine.TakeScreenshotAsync(
                    GetStr(args, "device"),
                    GetStr(args, "outPath"),
                    ct).ConfigureAwait(false),
                "capture_bugreport" => await _engine.CaptureBugreportAsync(
                    GetStr(args, "device"),
                    GetInt(args, "durationSeconds", 10),
                    ParsePreset(GetStr(args, "preset")),
                    GetBool(args, "redact", true),
                    GetStr(args, "outZipPath"),
                    ct).ConfigureAwait(false),
                "run_adb_shell" => await _engine.RunShellAsync(
                    GetStr(args, "device"),
                    RequireStr(args, "command"),
                    ct).ConfigureAwait(false),
                "tap" => await _engine.TapAsync(
                    GetStr(args, "device"),
                    RequireInt(args, "x"),
                    RequireInt(args, "y"),
                    GetNullableInt(args, "coordWidth"),
                    GetNullableInt(args, "coordHeight"),
                    ct).ConfigureAwait(false),
                "double_tap" => await _engine.DoubleTapAsync(
                    GetStr(args, "device"),
                    RequireInt(args, "x"),
                    RequireInt(args, "y"),
                    GetNullableInt(args, "coordWidth"),
                    GetNullableInt(args, "coordHeight"),
                    ct).ConfigureAwait(false),
                "long_press" => await _engine.LongPressAsync(
                    GetStr(args, "device"),
                    RequireInt(args, "x"),
                    RequireInt(args, "y"),
                    GetInt(args, "durationMs", 650),
                    GetNullableInt(args, "coordWidth"),
                    GetNullableInt(args, "coordHeight"),
                    ct).ConfigureAwait(false),
                "swipe" => await _engine.SwipeAsync(
                    GetStr(args, "device"),
                    RequireInt(args, "x1"),
                    RequireInt(args, "y1"),
                    RequireInt(args, "x2"),
                    RequireInt(args, "y2"),
                    GetInt(args, "durationMs", 300),
                    GetNullableInt(args, "coordWidth"),
                    GetNullableInt(args, "coordHeight"),
                    ct).ConfigureAwait(false),
                "scroll" => await _engine.ScrollAsync(
                    GetStr(args, "device"),
                    RequireInt(args, "x"),
                    RequireInt(args, "y"),
                    GetDouble(args, "deltaX", 0),
                    GetDouble(args, "deltaY", -0.5),
                    GetNullableInt(args, "coordWidth"),
                    GetNullableInt(args, "coordHeight"),
                    ct).ConfigureAwait(false),
                "input_text" => await _engine.InputTextAsync(
                    GetStr(args, "device"),
                    RequireStr(args, "text"),
                    ct).ConfigureAwait(false),
                "key_event" => await _engine.KeyEventAsync(
                    GetStr(args, "device"),
                    RequireInt(args, "keyCode"),
                    ct).ConfigureAwait(false),
                "device_action" => await _engine.DeviceActionAsync(
                    GetStr(args, "device"),
                    RequireStr(args, "action"),
                    ct).ConfigureAwait(false),
                "launch_app" => await _engine.LaunchAppAsync(
                    GetStr(args, "device"),
                    RequireStr(args, "package"),
                    ct).ConfigureAwait(false),
                "stop_app" => await _engine.StopAppAsync(
                    GetStr(args, "device"),
                    RequireStr(args, "package"),
                    ct).ConfigureAwait(false),
                "list_packages" => await _engine.ListPackagesAsync(
                    GetStr(args, "device"),
                    GetStr(args, "filter"),
                    GetBool(args, "thirdPartyOnly", true),
                    ct).ConfigureAwait(false),
                "get_current_app" => await _engine.GetCurrentAppAsync(
                    GetStr(args, "device"),
                    ct).ConfigureAwait(false),
                "get_ui_tree" => await _engine.GetUiTreeAsync(
                    GetStr(args, "device"),
                    ct).ConfigureAwait(false),
                "get_mirror_status" => await _engine.GetMirrorStatusAsync(
                    GetStr(args, "device"),
                    ct).ConfigureAwait(false),
                "get_perf_snapshot" => await _engine.GetPerfSnapshotAsync(
                    GetStr(args, "device"),
                    GetInt(args, "samples", 1),
                    1,
                    ct).ConfigureAwait(false),
                "wireless_discover" => await _engine.DiscoverWirelessAsync(ct).ConfigureAwait(false),
                "wireless_connect" => await _engine.ConnectWirelessAsync(
                    RequireStr(args, "host"),
                    GetInt(args, "port", 5555),
                    ct).ConfigureAwait(false),
                "wireless_disconnect" => await _engine.DisconnectWirelessAsync(
                    RequireStr(args, "host"),
                    GetInt(args, "port", 5555),
                    ct).ConfigureAwait(false),
                "wireless_pair" => await _engine.PairWirelessAsync(
                    RequireStr(args, "host"),
                    RequireInt(args, "port"),
                    RequireStr(args, "code"),
                    ct).ConfigureAwait(false),
                "enable_tcpip" => await _engine.EnableTcpIpAsync(
                    GetStr(args, "device"),
                    GetInt(args, "port", 5555),
                    ct).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unsupported tool: {name}"),
            };

            return SerializeResult(id, new
            {
                content = new[]
                {
                    new { type = "text", text = JsonSerializer.Serialize(result, ContentJson) },
                },
                isError = false,
            });
        }
        catch (Exception ex)
        {
            return SerializeResult(id, new
            {
                content = new[]
                {
                    new { type = "text", text = ex.Message },
                },
                isError = true,
            });
        }
    }

    private static string SerializeResult(JsonElement? id, object result)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id is { } elem ? JsonNode.Parse(elem.GetRawText()) : null,
            ["result"] = JsonSerializer.SerializeToNode(result, FrameJson),
        };
        return obj.ToJsonString(FrameJson);
    }

    private static string SerializeError(JsonElement? id, int code, string message)
    {
        var obj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id is { } elem ? JsonNode.Parse(elem.GetRawText()) : null,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message,
            },
        };
        return obj.ToJsonString(FrameJson);
    }

    private static string? GetStr(JsonElement args, string key)
        => args.ValueKind == JsonValueKind.Object
           && args.TryGetProperty(key, out var p)
           && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static string RequireStr(JsonElement args, string key)
        => GetStr(args, key) ?? throw new ArgumentException($"缺少必需参数：{key}");

    private static int GetInt(JsonElement args, string key, int fallback)
    {
        return GetNullableInt(args, key) ?? fallback;
    }

    private static int? GetNullableInt(JsonElement args, string key)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var p))
            return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v))
            return v;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var parsed))
            return parsed;
        return null;
    }

    private static double GetDouble(JsonElement args, string key, double fallback)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var p))
            return fallback;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var v))
            return v;
        if (p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), out var parsed))
            return parsed;
        return fallback;
    }

    private static int RequireInt(JsonElement args, string key)
    {
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var p))
        {
            if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v))
                return v;
            if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var parsed))
                return parsed;
        }
        throw new ArgumentException($"缺少整数参数：{key}");
    }

    private static bool GetBool(JsonElement args, string key, bool fallback)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(key, out var p))
            return fallback;
        return p.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        };
    }

    private static CapturePreset ParsePreset(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "crash" or "appcrash" => CapturePreset.AppCrash,
        "system" or "systemdiagnosis" => CapturePreset.SystemDiagnosis,
        _ => CapturePreset.MaxCapability,
    };

    private static Dictionary<string, object> ObjSchema(Dictionary<string, object> properties, string[]? required = null)
    {
        var d = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required is { Length: > 0 })
            d["required"] = required;
        return d;
    }

    private static object StrProp(string description) => new { type = "string", description };
    private static object IntProp(string description, int? @default = null)
        => @default is null
            ? new { type = "integer", description }
            : new { type = "integer", description, @default = @default.Value };
    private static object NumProp(string description, double? @default = null)
        => @default is null
            ? new { type = "number", description }
            : new { type = "number", description, @default = @default.Value };
    private static object BoolProp(string description, bool @default)
        => new { type = "boolean", description, @default };
}

public sealed record McpToolDefinition(string Name, string Description, Dictionary<string, object> InputSchema);
