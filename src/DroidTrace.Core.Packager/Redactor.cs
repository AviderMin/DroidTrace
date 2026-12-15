using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Packager;

/// <summary>
/// 一键脱敏开关。Literals 用于精确抹除已知设备标识（如 ro.serialno）。
/// 注意：默认同时抹除公网与私网 IPv4/IPv6（局域网 IP 亦属于敏感信息）。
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

    /// <summary>所有开关关闭且无 Literals：等价于不做任何脱敏。</summary>
    public bool IsNoOp =>
        !Phones && !PublicIps && !PrivateIps && !DeviceIds && !Tokens &&
        (Literals is null || Literals.Count == 0);
}

/// <summary>
/// 流式正则脱敏：手机号（含 +86/0086 与分隔符）、IPv4/IPv6（公网+私网）、IMEI / OAID(UUID)、
/// Bearer/Basic Token、裸 JWT 与 token/authorization 键值，以及精确设备标识。
/// 逐段处理，避免大文件整体载入内存，并尽量保留原始换行/字节。
/// </summary>
public static class Redactor
{
    // 手机号：可选国家码（+86 / 0086）+ 可选分隔符，11 位（1[3-9] 开头），容忍中间空格/连字符分组。
    private static readonly Regex Phone = new(
        @"(?<!\d)(?:\+?86|0086)?[-\s]?1[3-9](?:[-\s]?\d){9}(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex Ipv4 = new(
        @"(?<!\d)(?:\d{1,3}\.){3}\d{1,3}(?!\d)",
        RegexOptions.Compiled);

    // IPv6 候选：至少两个冒号分组；真正的合法性由 IPAddress.TryParse 二次校验，
    // 这样 12:34:56 之类时间串因解析失败不会被误伤。
    private static readonly Regex Ipv6 = new(
        @"(?<![0-9A-Fa-f:])(?:[0-9A-Fa-f]{0,4}:){2,}[0-9A-Fa-f]{0,4}(?![0-9A-Fa-f:])",
        RegexOptions.Compiled);

    private static readonly Regex Imei = new(
        @"(?<!\d)\d{15}(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex Oaid = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.Compiled);

    private static readonly Regex Bearer = new(
        @"\b(?:bearer|basic)\s+[A-Za-z0-9._\-+/=]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // 裸 JWT（header.payload.signature）。
    private static readonly Regex Jwt = new(
        @"\beyJ[A-Za-z0-9_\-]{4,}\.[A-Za-z0-9_\-]{4,}\.[A-Za-z0-9_\-]{4,}",
        RegexOptions.Compiled);

    // token / authorization / api key 之类的键值（无 Bearer 前缀也能兜住）。
    private static readonly Regex TokenKv = new(
        @"(?i)\b(access_token|refresh_token|id_token|token|authorization|api[_-]?key)\b\s*[:=]\s*[^\s""']+",
        RegexOptions.Compiled);

    public static string Redact(string text, RedactionOptions? options = null)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        options ??= RedactionOptions.All;

        if (options.Tokens)
        {
            text = Bearer.Replace(text, "Bearer [TOKEN]");
            text = Jwt.Replace(text, "[TOKEN]");
            text = TokenKv.Replace(text, "$1=[TOKEN]");
        }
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
            text = Ipv6.Replace(text, m =>
            {
                if (!IPAddress.TryParse(m.Value, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6)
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

    /// <summary>
    /// 流式脱敏。按"行"为单位脱敏以处理边界，但会先累积到完整换行再处理（不会把一行从中间切断），
    /// 直接写出原始换行（不强制 \r\n，不追加尾换行），从而尽量保持字节一致。
    /// 单行过长（如压缩成一行的 dump）超过 1MB 时强制分段以限制内存。
    /// </summary>
    public static async Task RedactStreamAsync(
        Stream input,
        Stream output,
        RedactionOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= RedactionOptions.All;
        using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 64 * 1024, leaveOpen: true);
        var pending = new StringBuilder();
        var buffer = new char[64 * 1024];
        const int MaxSegment = 1 << 20;

        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            pending.Append(buffer, 0, read);

            var lastNl = -1;
            for (var i = pending.Length - 1; i >= 0; i--)
            {
                if (pending[i] == '\n') { lastNl = i; break; }
            }

            if (lastNl >= 0)
            {
                var segment = pending.ToString(0, lastNl + 1);
                pending.Remove(0, lastNl + 1);
                await WriteRedactedAsync(output, segment, options, ct).ConfigureAwait(false);
            }
            else if (pending.Length > MaxSegment)
            {
                var segment = pending.ToString();
                pending.Clear();
                await WriteRedactedAsync(output, segment, options, ct).ConfigureAwait(false);
            }
        }

        if (pending.Length > 0)
            await WriteRedactedAsync(output, pending.ToString(), options, ct).ConfigureAwait(false);

        await output.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteRedactedAsync(Stream output, string segment, RedactionOptions options, CancellationToken ct)
    {
        var redacted = Redact(segment, options);
        var bytes = Encoding.UTF8.GetBytes(redacted);
        await output.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
            return true;

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv4MappedToIPv6)
                return IsPrivate(ip.MapToIPv4());
            var b6 = ip.GetAddressBytes();
            if ((b6[0] & 0xFE) == 0xFC) return true;               // ULA fc00::/7
            if (b6[0] == 0xFE && (b6[1] & 0xC0) == 0x80) return true; // 链路本地 fe80::/10
            return false;
        }

        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4)
            return false;
        if (bytes[0] == 10) return true;
        if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true;
        if (bytes[0] == 192 && bytes[1] == 168) return true;
        if (bytes[0] == 169 && bytes[1] == 254) return true;
        if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true; // CGNAT 100.64/10
        return false;
    }
}
