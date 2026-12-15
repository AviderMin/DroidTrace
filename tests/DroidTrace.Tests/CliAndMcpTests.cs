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

        public Task<CliCaptureDto> CaptureBugreportAsync(string? deviceSelector, int durationSeconds, CapturePreset preset, bool redact, string? outZipPath, CancellationToken ct = default)
            => Task.FromResult(new CliCaptureDto(7, "SN123", "Pixel 9", "Root", preset.ToString(), redact, durationSeconds, outZipPath ?? "out.zip", 2048, "# Report", []));

        public Task<CliShellDto> RunShellAsync(string? deviceSelector, string command, CancellationToken ct = default)
            => Task.FromResult(new CliShellDto(7, "SN123", command, "ok"));

        public Task<CliPhoneUseDto> TapAsync(string? deviceSelector, int x, int y, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "tap", $"{x},{y}"));

        public Task<CliPhoneUseDto> SwipeAsync(string? deviceSelector, int x1, int y1, int x2, int y2, int durationMs = 300, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "swipe", $"{x1},{y1}->{x2},{y2} {durationMs}ms"));

        public Task<CliPhoneUseDto> KeyEventAsync(string? deviceSelector, int keyCode, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "key_event", keyCode.ToString()));

        public Task<CliPhoneUseDto> InputTextAsync(string? deviceSelector, string text, CancellationToken ct = default)
            => Task.FromResult(new CliPhoneUseDto(7, "SN123", "input_text", text));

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

        var cap = (CliCommand.Capture)CliParser.Parse(["capture", "-d", "7", "-t", "20", "-p", "crash", "--no-redact", "-o", "bug.zip", "--json"]);
        Assert.AreEqual("7", cap.Device);
        Assert.AreEqual(20, cap.DurationSeconds);
        Assert.AreEqual(CapturePreset.AppCrash, cap.Preset);
        Assert.IsFalse(cap.Redact);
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
        Assert.AreEqual(17, tools.GetArrayLength());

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
}
