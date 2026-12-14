using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Packager;

/// <summary>
/// 一键脱敏开关。Literals 用于精确抹除已知设备标识（如 ro.serialno）。
/// 注意：默认同时抹除公网与私网 IPv4（局域网 IP 亦属于敏感信息）。
/// </summary>
public sealed record RedactionOptions(
    bool Phones = true,
    bool PublicIps = true,
    bool PrivateIps = true,
    bool DeviceIds = true,
    bool Tokens = true,
    IReadOnlyList<string>? Literals = null)
{
    public static RedactionOptions All { get; } = new();
    public static RedactionOptions None { get; } = new(false, false, false, false, false, null);
}

/// <summary>
/// 流式正则脱敏：手机号、IPv4（公网+私网）、IMEI / OAID(UUID)、Bearer Token，以及精确设备标识。
/// 逐行流式处理，避免大文件整体载入内存。
/// </summary>
public static class Redactor
{
    private static readonly Regex Phone = new(@"(?<!\d)1[3-9]\d{9}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Ipv4 = new(@"(?<!\d)(?:\d{1,3}\.){3}\d{1,3}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Imei = new(@"(?<!\d)\d{15}(?!\d)", RegexOptions.Compiled);
    private static readonly Regex Oaid = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.Compiled);
    private static readonly Regex Bearer = new(@"\bBearer\s+[A-Za-z0-9._\-]+", RegexOptions.Compiled);

    public static string Redact(string text, RedactionOptions? options = null)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        options ??= RedactionOptions.All;

        if (options.Tokens)
            text = Bearer.Replace(text, "Bearer [TOKEN]");
        if (options.Phones)
            text = Phone.Replace(text, "[PHONE]");
        if (options.DeviceIds)
        {
            text = Imei.Replace(text, "[IMEI]");
            text = Oaid.Replace(text, "[OAID]");
        }
        if (options.PublicIps || options.PrivateIps)
        {
            text = Ipv4.Replace(text, m =>
            {
                if (!IPAddress.TryParse(m.Value, out var ip))
                    return m.Value;
                return IsPrivate(ip)
                    ? (options.PrivateIps ? "[IP]" : m.Value)
                    : (options.PublicIps ? "[IP]" : m.Value);
            });
        }
        if (options.Literals is { Count: > 0 })
        {
            foreach (var literal in options.Literals)
            {
                if (!string.IsNullOrWhiteSpace(literal) && literal.Length >= 4)
                    text = text.Replace(literal, "[ID]", StringComparison.OrdinalIgnoreCase);
            }
        }
        return text;
    }

    public static async Task RedactStreamAsync(
        Stream input,
        Stream output,
        RedactionOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= RedactionOptions.All;
        using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        await using var writer = new StreamWriter(output, new UTF8Encoding(false), leaveOpen: true);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            await writer.WriteLineAsync(Redact(line, options)).ConfigureAwait(false);
        await writer.FlushAsync(ct).ConfigureAwait(false);
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
            return true;
        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4)
            return false;
        if (bytes[0] == 10) return true;
        if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
        if (bytes[0] == 192 && bytes[1] == 168) return true;
        if (bytes[0] == 169 && bytes[1] == 254) return true;
        return false;
    }
}
