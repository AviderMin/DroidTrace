using System.Text;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 纯函数形式的 ADB 协议编解码，便于单元测试。请求格式为 4 位大写十六进制长度 + 服务名。
/// </summary>
public static class AdbProtocol
{
    private static readonly Regex HostPortPattern = new(
        @"^(?:\[[0-9A-Fa-f:]+\]|[A-Za-z0-9._-]+):\d+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MdnsAddrPattern = new(
        @"^(?:\[(?<ip6>[0-9A-Fa-f:]+)\]|(?<ip4>\d{1,3}(?:\.\d{1,3}){3})):(?<port>\d+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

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
            TransportType = DetectTransportType(serial, usb),
        };
    }

    /// <summary>根据 usb 字段与序列号形态判定连接类型。</summary>
    public static AdbTransportType DetectTransportType(string serial, string? usb)
    {
        if (!string.IsNullOrEmpty(usb))
            return AdbTransportType.Usb;

        if (LooksLikeHostPort(serial))
            return AdbTransportType.WirelessTcpIp;

        if (LooksLikeTlsService(serial))
            return AdbTransportType.WirelessTls;

        return AdbTransportType.Unknown;
    }

    public static bool LooksLikeHostPort(string serial)
        => !string.IsNullOrEmpty(serial) && HostPortPattern.IsMatch(serial);

    public static bool LooksLikeTlsService(string serial)
        => !string.IsNullOrEmpty(serial)
           && (serial.Contains("_adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase)
               || serial.Contains("_adb-tls-pairing._tcp", StringComparison.OrdinalIgnoreCase));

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

    /// <summary>解析 host:connect / host:disconnect 返回文本为结构化结果。</summary>
    public static AdbConnectResult ParseConnectResponse(string message, bool ok)
    {
        var text = message ?? string.Empty;
        if (text.Contains("already connected", StringComparison.OrdinalIgnoreCase))
            return new AdbConnectResult(AdbConnectStatus.AlreadyConnected, text.Trim());
        if (text.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || text.Contains("timeout", StringComparison.OrdinalIgnoreCase))
            return new AdbConnectResult(AdbConnectStatus.Timeout, text.Trim());
        if (text.Contains("failed to connect", StringComparison.OrdinalIgnoreCase)
            || text.Contains("cannot", StringComparison.OrdinalIgnoreCase)
            || text.Contains("unable", StringComparison.OrdinalIgnoreCase))
            return new AdbConnectResult(AdbConnectStatus.Failed, text.Trim());
        if (text.Contains("unknown host service", StringComparison.OrdinalIgnoreCase))
            return new AdbConnectResult(AdbConnectStatus.Unsupported, text.Trim());
        if (ok && text.Contains("connected to", StringComparison.OrdinalIgnoreCase))
            return new AdbConnectResult(AdbConnectStatus.Success, text.Trim());
        return new AdbConnectResult(ok ? AdbConnectStatus.Success : AdbConnectStatus.Failed, text.Trim());
    }

    /// <summary>解析 host:pair 返回文本。</summary>
    public static AdbPairResult ParsePairResponse(string message, bool ok)
    {
        var text = message ?? string.Empty;
        var success = ok && text.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase);
        if (!success && text.Contains("unknown host service", StringComparison.OrdinalIgnoreCase))
            text = "当前 adb server 不支持 host:pair（需 adb 30+ / Android 11+ 无线调试）。" + text;
        return new AdbPairResult(success, text.Trim());
    }

    /// <summary>解析 host:mdns:services 的文本列表。</summary>
    public static IReadOnlyList<MdnsService> ParseMdnsServices(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return Array.Empty<MdnsService>();

        var list = new List<MdnsService>();
        foreach (var rawLine in payload.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0
                || line.StartsWith("List of", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("adb mdns", StringComparison.OrdinalIgnoreCase))
                continue;

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2)
                continue;

            var addrToken = tokens[^1];
            var match = MdnsAddrPattern.Match(addrToken);
            if (!match.Success)
                continue;

            var ip = match.Groups["ip6"].Success ? match.Groups["ip6"].Value : match.Groups["ip4"].Value;
            if (!int.TryParse(match.Groups["port"].Value, out var port))
                continue;
            var name = tokens[0];
            var type = tokens.Length >= 3 ? tokens[1] : DeriveMdnsType(name);
            list.Add(new MdnsService(name, type, ip, port, line));
        }
        return list;
    }

    private static string DeriveMdnsType(string name)
    {
        if (name.Contains("_adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase))
            return "_adb-tls-connect._tcp";
        if (name.Contains("_adb-tls-pairing._tcp", StringComparison.OrdinalIgnoreCase))
            return "_adb-tls-pairing._tcp";
        return string.Empty;
    }
}
