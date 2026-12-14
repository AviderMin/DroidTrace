using DroidTrace.Core.Adb;

namespace DroidTrace.Tests;

[TestClass]
public sealed class AdbProtocolTests
{
    [TestMethod]
    public void EncodeRequest_FormatsLengthPrefixedFrame()
    {
        Assert.AreEqual("000Chost:version", AdbProtocol.EncodeRequest("host:version"));
        Assert.AreEqual("0014host:track-devices-l", AdbProtocol.EncodeRequest("host:track-devices-l"));
    }

    [TestMethod]
    public void ParseDevicesPayload_ParsesTransportIdAndState()
    {
        const string payload =
            "emulator-5554\tdevice product:sdk_gphone model:Pixel_5 device:generic usb:1-1 transport_id:1\n" +
            "R58M123ABC\toffline transport_id:3\n" +
            "\n";

        var devices = AdbProtocol.ParseDevicesPayload(payload);

        Assert.AreEqual(2, devices.Length);
        Assert.AreEqual("emulator-5554", devices[0].Serial);
        Assert.AreEqual(1, devices[0].TransportId);
        Assert.AreEqual(AdbDeviceState.Device, devices[0].State);
        Assert.AreEqual("Pixel_5", devices[0].Model);
        Assert.IsTrue(devices[0].IsOnline);

        Assert.AreEqual(AdbDeviceState.Offline, devices[1].State);
        Assert.AreEqual(3, devices[1].TransportId);
        Assert.IsFalse(devices[1].IsOnline);
    }

    [TestMethod]
    public void ParseDevicesPayload_HandlesNoPermissionsAndEmpty()
    {
        Assert.AreEqual(0, AdbProtocol.ParseDevicesPayload("").Length);
        var devices = AdbProtocol.ParseDevicesPayload("XYZ no permissions (user in plugdev group) transport_id:9");
        Assert.AreEqual(1, devices.Length);
        Assert.AreEqual(AdbDeviceState.NoPermissions, devices[0].State);
        Assert.AreEqual(9, devices[0].TransportId);
    }

    [DataTestMethod]
    [DataRow("device", AdbDeviceState.Device)]
    [DataRow("offline", AdbDeviceState.Offline)]
    [DataRow("unauthorized", AdbDeviceState.Unauthorized)]
    [DataRow("recovery", AdbDeviceState.Recovery)]
    [DataRow("bootloader", AdbDeviceState.Bootloader)]
    [DataRow("weird", AdbDeviceState.Unknown)]
    public void ParseState_MapsTokens(string token, AdbDeviceState expected)
        => Assert.AreEqual(expected, AdbProtocol.ParseState(token));
}
