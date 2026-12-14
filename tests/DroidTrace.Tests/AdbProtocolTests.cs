using System.Globalization;
using System.Text;
using DroidTrace.Core.Adb;

namespace DroidTrace.Tests;

[TestClass]
public sealed class AdbProtocolTests
{
    private static void AssertFrame(string service)
    {
        var frame = AdbProtocol.EncodeRequest(service);
        var declared = int.Parse(frame[..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        Assert.AreEqual(Encoding.ASCII.GetByteCount(service), declared, $"长度头不匹配: {service}");
        Assert.AreEqual(service, frame[4..]);
    }

    [TestMethod]
    public void EncodeRequest_FormatsLengthPrefixedFrame()
    {
        Assert.AreEqual("000Chost:version", AdbProtocol.EncodeRequest("host:version"));
        Assert.AreEqual("0014host:track-devices-l", AdbProtocol.EncodeRequest("host:track-devices-l"));
    }

    [TestMethod]
    public void EncodeRequest_TransportId_UsesCorrectServiceAndLength()
    {
        // 关键回归：transport_id 路由必须使用 host:transport-id:，绝不能是 host:transport:<id>
        Assert.AreEqual("0013host:transport-id:2", AdbProtocol.EncodeRequest("host:transport-id:2"));
        AssertFrame("host:transport-id:42");
    }

    [TestMethod]
    public void HostServiceFrames_EncodedWithLengthHeader()
    {
        AssertFrame("host:connect:192.168.1.5:5555");
        AssertFrame("host:disconnect:192.168.1.5:5555");
        AssertFrame("host:pair:123456:192.168.1.5:37123");
        AssertFrame("host:mdns:services");
        AssertFrame("tcpip:5555");
    }

    [TestMethod]
    public void ParseDevicesPayload_ParsesTransportIdAndState()
    {
        const string payload =
            "emulator-5554\tdevice product:sdk_gphone model:Pixel_5 device:generic usb:1-1 transport_id:1\n" +
            "R58M123ABC\toffline transport_id:3\n" +
            "\n";

        var devices = AdbProtocol.ParseDevicesPayload(payload);

        Assert.HasCount(2, devices);
        Assert.AreEqual("emulator-5554", devices[0].Serial);
        Assert.AreEqual(1, devices[0].TransportId);
        Assert.AreEqual(AdbDeviceState.Device, devices[0].State);
        Assert.AreEqual(AdbTransportType.Usb, devices[0].TransportType);

        Assert.AreEqual(AdbDeviceState.Offline, devices[1].State);
        Assert.AreEqual(3, devices[1].TransportId);
    }

    [TestMethod]
    public void ParseDevicesPayload_DetectsThreeTransportTypes()
    {
        const string payload =
            "R58M123ABC\tdevice usb:1-1 model:Pixel_7 transport_id:1\n" +
            "192.168.1.5:5555\tdevice model:Redmi transport_id:2\n" +
            "adb-XXXXYYYY-zzzzzz._adb-tls-connect._tcp\tdevice model:OnePlus transport_id:3\n";

        var devices = AdbProtocol.ParseDevicesPayload(payload);

        Assert.HasCount(3, devices);
        Assert.AreEqual(AdbTransportType.Usb, devices[0].TransportType);
        Assert.AreEqual(AdbTransportType.WirelessTcpIp, devices[1].TransportType);
        Assert.AreEqual(AdbTransportType.WirelessTls, devices[2].TransportType);
    }

    [DataTestMethod]
    [DataRow("R58M", "1-1", AdbTransportType.Usb)]
    [DataRow("192.168.1.5:5555", null, AdbTransportType.WirelessTcpIp)]
    [DataRow("[fe80::1]:5555", null, AdbTransportType.WirelessTcpIp)]
    [DataRow("adb-XXXX-YYYY._adb-tls-connect._tcp", null, AdbTransportType.WirelessTls)]
    [DataRow("emulator-5554", null, AdbTransportType.Unknown)]
    public void DetectTransportType_Maps(string serial, string? usb, AdbTransportType expected)
        => Assert.AreEqual(expected, AdbProtocol.DetectTransportType(serial, usb));

    [TestMethod]
    public void ParseConnectResponse_MapsStatuses()
    {
        Assert.AreEqual(AdbConnectStatus.Success, AdbProtocol.ParseConnectResponse("connected to 192.168.1.5:5555", true).Status);
        Assert.AreEqual(AdbConnectStatus.AlreadyConnected, AdbProtocol.ParseConnectResponse("already connected to 192.168.1.5:5555", true).Status);
        Assert.AreEqual(AdbConnectStatus.Failed, AdbProtocol.ParseConnectResponse("failed to connect to 192.168.1.5:5555", false).Status);
        Assert.AreEqual(AdbConnectStatus.Timeout, AdbProtocol.ParseConnectResponse("connection timed out", false).Status);
    }

    [TestMethod]
    public void ParsePairResponse_DetectsSuccess()
    {
        Assert.IsTrue(AdbProtocol.ParsePairResponse("Successfully paired to 192.168.1.5:37123", true).Success);
        Assert.IsFalse(AdbProtocol.ParsePairResponse("Failed: wrong password", false).Success);
    }

    [TestMethod]
    public void ParseMdnsServices_ParsesList()
    {
        const string payload =
            "List of discovered mdns services\n" +
            "adb-AAA\t_adb-tls-connect._tcp\t192.168.1.5:41013\n" +
            "adb-BBB\t_adb-tls-pairing._tcp\t192.168.1.5:41014\n";

        var services = AdbProtocol.ParseMdnsServices(payload);

        Assert.HasCount(2, services);
        Assert.AreEqual("adb-AAA", services[0].Name);
        Assert.AreEqual("192.168.1.5", services[0].Ip);
        Assert.AreEqual(41013, services[0].Port);
        Assert.AreEqual("_adb-tls-pairing._tcp", services[1].Type);
    }

    [TestMethod]
    public void ParseState_MapsTokens()
    {
        Assert.AreEqual(AdbDeviceState.Device, AdbProtocol.ParseState("device"));
        Assert.AreEqual(AdbDeviceState.Offline, AdbProtocol.ParseState("offline"));
        Assert.AreEqual(AdbDeviceState.Unauthorized, AdbProtocol.ParseState("unauthorized"));
        Assert.AreEqual(AdbDeviceState.Unknown, AdbProtocol.ParseState("weird"));
    }
}
