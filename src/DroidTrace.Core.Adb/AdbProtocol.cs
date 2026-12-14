using System.Text;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 纯函数形式的 ADB 协议编解码，便于单元测试。请求格式为 4 位大写十六进制长度 + 服务名。
/// </summary>
public static class AdbProtocol
{
    /// <summary>把服务名编码为 ADB 请求帧（ASCII 字符串形式，如 "000Chost:version"）。</summary>
    public static string EncodeRequest(string service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var length = Encoding.ASCII.GetByteCount(service);
        if (length is < 0 or > 0xFFFF)
            throw new ArgumentOutOfRangeException(nameof(service), "服务名长度超出 ADB 帧上限。");
        return length.ToString("X4") + service;
    }

    /// <summary>解析 host:devices-l 的负载（多行文本）。</summary>
    public static AdbDevice[] ParseDevicesPayload(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return Array.Empty<AdbDevice>();

        var result = new List<AdbDevice>();
        foreach (var rawLine in payload.Split('\n'))
        {
            var line = rawLine.Trim('\r', ' ', '\t');
            if (line.Length == 0)
                continue;
            var device = ParseDeviceLine(line);
            if (device is not null)
                result.Add(device);
        }
        return result.ToArray();
    }

    private static AdbDevice? ParseDeviceLine(string line)
    {
        // 形如: "<serial>\t<state> key:value key:value ..."
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return null;

        var serial = parts[0];
        string stateToken;
        int indexAfterState;
        if (string.Equals(parts[1], "no", StringComparison.OrdinalIgnoreCase)
            && parts.Length > 2
            && string.Equals(parts[2], "permissions", StringComparison.OrdinalIgnoreCase))
        {
            stateToken = "no permissions";
            indexAfterState = 3;
        }
        else
        {
            stateToken = parts[1];
            indexAfterState = 2;
        }

        var model = default(string);
        var product = default(string);
        var device = default(string);
        var usb = default(string);
        var transportId = -1;

        for (var i = indexAfterState; i < parts.Length; i++)
        {
            var token = parts[i];
            var colon = token.IndexOf(':');
            if (colon <= 0)
                continue;
            var key = token[..colon];
            var value = token[(colon + 1)..];
            switch (key)
            {
                case "model": model = value; break;
                case "product": product = value; break;
                case "device": device = value; break;
                case "usb": usb = value; break;
                case "transport_id":
                    if (int.TryParse(value, out var id))
                        transportId = id;
                    break;
            }
        }

        return new AdbDevice
        {
            Serial = serial,
            TransportId = transportId,
            State = ParseState(stateToken),
            Model = model,
            Product = product,
            Device = device,
            Usb = usb,
        };
    }

    /// <summary>把状态字符串映射为枚举。</summary>
    public static AdbDeviceState ParseState(string token) => token.ToLowerInvariant() switch
    {
        "device" => AdbDeviceState.Device,
        "offline" => AdbDeviceState.Offline,
        "unauthorized" => AdbDeviceState.Unauthorized,
        "authorizing" => AdbDeviceState.Authorizing,
        "no permissions" => AdbDeviceState.NoPermissions,
        "recovery" => AdbDeviceState.Recovery,
        "sideload" => AdbDeviceState.Sideload,
        "bootloader" => AdbDeviceState.Bootloader,
        _ => AdbDeviceState.Unknown,
    };
}
