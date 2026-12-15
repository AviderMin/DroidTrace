using System.Text.Json;
using DroidTrace.Cli;
using DroidTrace.Core.Adb;
using DroidTrace.Core.Capture;

namespace DroidTrace.Tests;

[TestClass]
public sealed class CliAndMcpTests
{
    private sealed class FakeEngine : IDroidTraceEngine
    {
        public Task<IReadOnlyList<CliDeviceDto>> ListDevicesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<CliDeviceDto>>(
            [
                new CliDeviceDto(7, "192.168.1.20:5555", "SN123", "Device", "WirelessTcpIp", "Pixel 9", "15", "Granted", "su ok"),
            ]);

        public Task<CliDeviceInfoDto> GetDeviceInfoAsync(string? deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new CliDeviceInfoDto(7, "192.168.1.20:5555", "SN123", "WirelessTcpIp", "Pixel 9", "Google", "tokay", "15", 35, "AP3A", "Granted", "su ok", "机型：Pixel 9"));

        public Task<CliProbeDto> ProbeDeviceAsync(string? deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new CliProbeDto(7, "SN123", "Root", "Granted", "su ok", ["KernelLog"], ["logcat_all -> logs/logcat_all.txt"]));

        public Task<CliScreenshotDto> TakeScreenshotAsync(string? deviceSelector, string? outPath, CancellationToken ct = default)
            => Task.FromResult(new CliScreenshotDto(7, "SN123", outPath ?? "shot.png", 1024));

        public Task<byte[]> GetScreenPngAsync(string? deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new byte[] { 1, 2, 3 });

        public Task<CliCaptureDto> CaptureBugreportAsync(string? deviceSelector, int durationSeconds, CapturePreset preset, string? outZipPath, CancellationToken ct = default)
            => Task.FromResult(new CliCaptureDto(7, "SN123", "Pixel 9", "Root", preset.ToString(), durationSeconds, outZipPath ?? "out.zip", 2048, "# Report", []));

        public Task<CliShellDto> RunShellAsync(string? deviceSelector, string command, CancellationToken ct = default)
            => Task.FromResult(new CliShellDto(7, "SN123", command, "ok"));

        public Task<CliSelectDeviceDto> SelectDeviceAsync(string deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new CliSelectDeviceDto(7, "SN123", "Pixel 9", false, $"已选择 {deviceSelector}"));

        public Task<CliAgentStatusDto> GetAgentStatusAsync(string? deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new CliAgentStatusDto(true, true, true, "Ready", 7, "Pixel 9", false, null, null, null, Array.Empty<object>()));

        public Task<CliPhoneUseDto> TapAsync(string? deviceSelector, int x, int y, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "tap", $"{x},{y}", "scrcpy-control"));

        public Task<CliPhoneUseDto> DoubleTapAsync(string? deviceSelector, int x, int y, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "double_tap", $"{x},{y}", "scrcpy-control"));

        public Task<CliPhoneUseDto> LongPressAsync(string? deviceSelector, int x, int y, int durationMs = 650, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "long_press", $"{x},{y} {durationMs}ms", "scrcpy-control"));

        public Task<CliPhoneUseDto> SwipeAsync(string? deviceSelector, int x1, int y1, int x2, int y2, int durationMs = 300, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "swipe", $"{x1},{y1}->{x2},{y2} {durationMs}ms", "scrcpy-control"));

        public Task<CliPhoneUseDto> ScrollAsync(string? deviceSelector, int x, int y, double deltaX, double deltaY, int? coordWidth = null, int? coordHeight = null, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "scroll", $"{x},{y} {deltaX},{deltaY}", "scrcpy-control"));

        public Task<CliPhoneUseDto> KeyEventAsync(string? deviceSelector, int keyCode, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "key_event", keyCode.ToString(), "scrcpy-control"));

        public Task<CliPhoneUseDto> InputTextAsync(string? deviceSelector, string text, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "input_text", text, "scrcpy-control"));

        public Task<CliPhoneUseDto> DeviceActionAsync(string? deviceSelector, string subAction, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "device_action", subAction, "scrcpy-control"));

        public Task<CliPhoneUseDto> LaunchAppAsync(string? deviceSelector, string packageOrComponent, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "launch_app", packageOrComponent, "adb-am"));

        public Task<CliPhoneUseDto> StopAppAsync(string? deviceSelector, string packageName, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "stop_app", packageName, "adb-am"));

        public Task<CliPhoneUseDto> ListPackagesAsync(string? deviceSelector, string? filter = null, bool thirdPartyOnly = true, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "list_packages", null, "adb-pm", new[] { "com.android.settings" }));

        public Task<CliPhoneUseDto> GetCurrentAppAsync(string? deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "get_current_app", null, "adb-dumpsys", new { package = "com.android.settings", activity = ".Settings" }));

        public Task<CliUiTreeDto> GetUiTreeAsync(string? deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new CliUiTreeDto(7, "SN123", 1080, 2400, 1,
                [new DroidTrace.Core.Scrcpy.UiNodeInfo("设置", null, "com.android.settings:id/title", "TextView", true, true, false, 100, 200, 300, 280, 200, 240)]));

        public Task<CliMirrorStatusDto> GetMirrorStatusAsync(string? deviceSelector, CancellationToken ct = default)
            => Task.FromResult(new CliMirrorStatusDto(true, true, 7, "SN123", true, true, true, 720, 1600, 59.8, "HW-MFT#0"));

        public Task<CliPerfDto> GetPerfSnapshotAsync(string? deviceSelector, int samples = 1, int intervalSeconds = 1, CancellationToken ct = default)
            => Task.FromResult(new CliPerfDto(
                7,
                "SN123",
                true,
                samples,
                new PerfStats(
                    samples,
                    118.4, 118.4, 118.4,
                    305, 305,
                    5931, 5931, "MB/s",
                    [new CpuClusterStats("C0-3", 1075, 1075, 1805)]),
                [new PerfSample(1, DateTimeOffset.Now, 118.4, "drm_sde", [new CpuClusterFreq("policy0", "0-3", 1075, 1805)], 305, 670, 19, "kgsl", 5931, "MB/s", 10437, "qcom_ddr_bw")]));

        public Task<IReadOnlyList<MdnsService>> DiscoverWirelessAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MdnsService>>([new MdnsService("adb-pixel", "_adb-tls-connect._tcp", "192.168.1.20", 38123, "raw")]);

        public Task<AdbConnectResult> ConnectWirelessAsync(string host, int port, CancellationToken ct = default)
            => Task.FromResult(new AdbConnectResult(AdbConnectStatus.Success, $"connected to {host}:{port}"));

        public Task<AdbConnectResult> DisconnectWirelessAsync(string host, int port, CancellationToken ct = default)
            => Task.FromResult(new AdbConnectResult(AdbConnectStatus.Success, "disconnected"));

        public Task<AdbPairResult> PairWirelessAsync(string host, int port, string code, CancellationToken ct = default)
            => Task.FromResult(new AdbPairResult(true, "paired"));

        public Task<CliTcpIpDto> EnableTcpIpAsync(string? deviceSelector, int port, CancellationToken ct = default)
            => Task.FromResult(new CliTcpIpDto(7, "SN123", port, "192.168.1.20", new AdbConnectResult(AdbConnectStatus.Success, "restarting")));
    }

    [TestMethod]
    public void CliParser_ParsesCommonSubcommands()
    {
        Assert.IsInstanceOfType<CliCommand.Mcp>(CliParser.Parse(["mcp"]));

        var devs = (CliCommand.Devices)CliParser.Parse(["devices", "--json"]);
        Assert.IsTrue(devs.Json);

        var cap = (CliCommand.Capture)CliParser.Parse(["capture", "-d", "7", "-t", "20", "-p", "crash", "-o", "bug.zip", "--json"]);
        Assert.AreEqual("7", cap.Device);
        Assert.AreEqual(20, cap.DurationSeconds);
        Assert.AreEqual(CapturePreset.AppCrash, cap.Preset);
        
        Assert.AreEqual("bug.zip", cap.OutZipPath);
        Assert.IsTrue(cap.Json);

        var pair = (CliCommand.WirelessPair)CliParser.Parse(["wireless", "pair", "192.168.1.8:37123", "456789"]);
        Assert.AreEqual("192.168.1.8", pair.Host);
        Assert.AreEqual(37123, pair.Port);
        Assert.AreEqual("456789", pair.Code);

        var perf = (CliCommand.Perf)CliParser.Parse(["perf", "-d", "7", "-n", "3", "--json"]);
        Assert.AreEqual("7", perf.Device);
        Assert.AreEqual(3, perf.Samples);
        Assert.IsTrue(perf.Json);

        var tap = (CliCommand.Tap)CliParser.Parse(["tap", "-d", "7", "360", "800", "--json"]);
        Assert.AreEqual(360, tap.X);
        Assert.AreEqual(800, tap.Y);
        Assert.IsTrue(tap.Json);

        var scroll = (CliCommand.Scroll)CliParser.Parse(["scroll", "500", "900", "-0.6"]);
        Assert.AreEqual(500, scroll.X);
        Assert.AreEqual(-0.6, scroll.DeltaY, 0.001);

        Assert.IsInstanceOfType<CliCommand.UiTree>(CliParser.Parse(["ui-tree", "--json"]));
        Assert.IsInstanceOfType<CliCommand.MirrorStatus>(CliParser.Parse(["mirror-status"]));
        Assert.AreEqual("3", ((CliCommand.SelectDevice)CliParser.Parse(["select-device", "3"])).Device);
        Assert.IsInstanceOfType<CliCommand.AgentStatus>(CliParser.Parse(["agent-status", "--json"]));
        Assert.AreEqual("home", ((CliCommand.DeviceAction)CliParser.Parse(["action", "home"])).SubAction);
        Assert.AreEqual("com.android.settings", ((CliCommand.LaunchApp)CliParser.Parse(["launch", "com.android.settings"])).Package);

        Assert.ThrowsExactly<ArgumentException>(() => CliParser.Parse(["unknowncmd"]));
    }

    [TestMethod]
    public async Task McpServer_HandlesInitializeToolsListPingAndToolCall()
    {
        var inputLines = string.Join("\n",
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"list_devices","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get_perf_snapshot","arguments":{"samples":2}}}""",
            """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"non_existent","arguments":{}}}""");

        using var reader = new StringReader(inputLines);
        using var writer = new StringWriter();
        var server = new McpServer(new FakeEngine());
        await server.RunAsync(reader, writer);

        var lines = writer.ToString()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(6, lines.Length);

        using var initDoc = JsonDocument.Parse(lines[0]);
        Assert.AreEqual(1, initDoc.RootElement.GetProperty("id").GetInt32());
        Assert.AreEqual(McpServer.ProtocolVersion, initDoc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());

        using var pingDoc = JsonDocument.Parse(lines[1]);
        Assert.AreEqual(2, pingDoc.RootElement.GetProperty("id").GetInt32());

        using var listDoc = JsonDocument.Parse(lines[2]);
        var tools = listDoc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.AreEqual(29, tools.GetArrayLength());

        using var callDoc = JsonDocument.Parse(lines[3]);
        Assert.IsFalse(callDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        var text = callDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.IsTrue(text.Contains("Pixel 9", StringComparison.Ordinal));

        using var perfDoc = JsonDocument.Parse(lines[4]);
        Assert.IsFalse(perfDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
        var perfText = perfDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.IsTrue(perfText.Contains("118.4", StringComparison.Ordinal));

        using var errDoc = JsonDocument.Parse(lines[5]);
        Assert.AreEqual(-32602, errDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task CliRunner_ExecutesDevicesAndPerfJsonCommands()
    {
        using var input = new StringReader("");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var code = await CliRunner.ExecuteAsync(["devices", "--json"], new FakeEngine(), input, stdout, stderr);
        Assert.AreEqual(0, code);
        Assert.AreEqual("", stderr.ToString());
        Assert.IsTrue(stdout.ToString().Contains("Pixel 9", StringComparison.Ordinal));

        using var perfOut = new StringWriter();
        using var perfErr = new StringWriter();
        var perfCode = await CliRunner.ExecuteAsync(["perf", "-n", "2", "--json"], new FakeEngine(), new StringReader(""), perfOut, perfErr);
        Assert.AreEqual(0, perfCode);
        Assert.AreEqual("", perfErr.ToString());
        Assert.IsTrue(perfOut.ToString().Contains("5931", StringComparison.Ordinal));
    }

    [TestMethod]
    public void CliParser_SupportsInlineValueAndRejectsMissingValue()
    {
        var cap = (CliCommand.Capture)CliParser.Parse(["capture", "--duration=60", "-p", "system"]);
        Assert.AreEqual(60, cap.DurationSeconds);
        Assert.AreEqual(CapturePreset.SystemDiagnosis, cap.Preset);

        Assert.ThrowsExactly<ArgumentException>(() => CliParser.Parse(["screenshot", "-o"]));
    }

    [TestMethod]
    public async Task McpServer_BatchArray_ReturnsArrayOfResponses()
    {
        var batch = """[{"jsonrpc":"2.0","id":1,"method":"ping"},{"jsonrpc":"2.0","id":2,"method":"ping"}]""";
        var server = new McpServer(new FakeEngine());

        var response = await server.ProcessLineAsync(batch);

        Assert.IsNotNull(response);
        using var doc = JsonDocument.Parse(response!);
        Assert.AreEqual(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.AreEqual(2, doc.RootElement.GetArrayLength());
        Assert.AreEqual(1, doc.RootElement[0].GetProperty("id").GetInt32());
    }

    [TestMethod]
    public async Task McpServer_TapTool_RoutesAndSucceeds()
    {
        var server = new McpServer(new FakeEngine());
        const string request =
            """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"tap","arguments":{"x":10,"y":20}}}""";

        var response = await server.ProcessLineAsync(request);
        Assert.IsNotNull(response);

        using var doc = JsonDocument.Parse(response!);
        var result = doc.RootElement.GetProperty("result");
        Assert.IsFalse(result.GetProperty("isError").GetBoolean());
        var text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        StringAssert.Contains(text, "\"action\": \"tap\"");
        StringAssert.Contains(text, "10,20");
    }

    [TestMethod]
    public async Task McpServer_GetScreen_ReturnsImageContent()
    {
        var server = new McpServer(new FakeEngine());
        const string request =
            """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"get_screen","arguments":{}}}""";

        var response = await server.ProcessLineAsync(request);
        Assert.IsNotNull(response);

        using var doc = JsonDocument.Parse(response!);
        var content = doc.RootElement.GetProperty("result").GetProperty("content");
        Assert.AreEqual("image", content[0].GetProperty("type").GetString());
        Assert.AreEqual("image/png", content[0].GetProperty("mimeType").GetString());
        Assert.AreEqual(Convert.ToBase64String(new byte[] { 1, 2, 3 }), content[0].GetProperty("data").GetString());
    }

    [TestMethod]
    public async Task McpServer_AgentMirrorAndUiTreeTools_Succeed()
    {
        var server = new McpServer(new FakeEngine());
        var treeResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":20,"method":"tools/call","params":{"name":"get_ui_tree","arguments":{}}}""");
        var statusResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":21,"method":"tools/call","params":{"name":"get_mirror_status","arguments":{}}}""");
        var lpResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":22,"method":"tools/call","params":{"name":"long_press","arguments":{"x":120,"y":340,"durationMs":800}}}""");
        var scrollResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":23,"method":"tools/call","params":{"name":"scroll","arguments":{"x":200,"y":400,"deltaY":-0.5}}}""");

        using var treeDoc = JsonDocument.Parse(treeResp!);
        var treeText = treeDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        StringAssert.Contains(treeText, "设置");
        StringAssert.Contains(treeText, "com.android.settings:id/title");
        StringAssert.Contains(statusResp!, "HW-MFT#0");
        StringAssert.Contains(lpResp!, "800ms");
        StringAssert.Contains(scrollResp!, "scroll");

        var selResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":24,"method":"tools/call","params":{"name":"select_device","arguments":{"device":"7"}}}""");
        var agResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":25,"method":"tools/call","params":{"name":"get_agent_status","arguments":{}}}""");
        var actResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":26,"method":"tools/call","params":{"name":"device_action","arguments":{"action":"home"}}}""");
        var launchResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":27,"method":"tools/call","params":{"name":"launch_app","arguments":{"package":"com.android.settings"}}}""");
        var curResp = await server.ProcessLineAsync("""{"jsonrpc":"2.0","id":28,"method":"tools/call","params":{"name":"get_current_app","arguments":{}}}""");

        StringAssert.Contains(selResp!, "Pixel 9");
        StringAssert.Contains(agResp!, "allowAgentShell");
        StringAssert.Contains(actResp!, "home");
        StringAssert.Contains(launchResp!, "com.android.settings");
        StringAssert.Contains(curResp!, ".Settings");
    }

    [TestMethod]
    public async Task Engine_RunShell_BlocksDestructiveCommandBeforeExecution()
    {
        var engine = new DroidTraceEngine();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => engine.RunShellAsync(null, "rm -rf /data/", default));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => engine.RunShellAsync(null, "find /data -delete", default));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => engine.RunShellAsync(null, "echo $(id)", default));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => engine.RunShellAsync(null, "echo hi;su -c id", default));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => engine.RunShellAsync(null, "echo x 1>/dev/block/by-name/boot", default));
    }

    [TestMethod]
    public async Task AgentBridgeClient_WhenDesktopOnlineAndBridgeReturnsError_FailsClosedOnAllControlledEndpoints()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource();

        // 模拟在线桌面端 Bridge 返回 HTTP 500，验证所有受控接口均抛出异常而不静默回落直连 ADB。
        var serverTask = Task.Run(async () =>
        {
            var body = "{\"error\":\"bridge-internal-500\"}";
            var resp = $"HTTP/1.1 500 Internal Server Error\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            var respBytes = System.Text.Encoding.ASCII.GetBytes(resp);
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var tcp = await listener.AcceptTcpClientAsync(cts.Token);
                    using var s = tcp.GetStream();
                    var buf = new byte[4096];
                    _ = await s.ReadAsync(buf, cts.Token);
                    await s.WriteAsync(respBytes, cts.Token);
                }
                catch { break; }
            }
        });

        var descPath = Path.Combine(Path.GetTempPath(), $"dt_bridge_test_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(descPath,
                $$"""{"port":{{port}},"pid":{{Environment.ProcessId}},"token":"test-tok"}""");
            var client = new AgentBridgeClient(descPath);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => client.TryExecuteActionAsync(new { action = "tap", x = 1, y = 2 }, default));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => client.TrySelectDeviceAsync("1", default));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => client.TryGetUiTreeAsync(null, default));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => client.TryGetScreenAsync(null, default));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => client.TryExecuteShellAsync(null, "getprop", 5, default));
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            try { await serverTask; } catch { }
            if (File.Exists(descPath)) File.Delete(descPath);
        }
    }
}
