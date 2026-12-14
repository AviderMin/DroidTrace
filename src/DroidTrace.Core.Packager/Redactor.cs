using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DroidTrace.Core.Packager;

/// <summary>一键脱敏开关：控制各类敏感字段是否替换。</summary>
public sealed record RedactionOptions(
    bool Phones = true,
    bool PublicIps = true,
    bool DeviceIds = true,
    bool Tokens = true)
{
    public static RedactionOptions All { get; } = new();
    public static RedactionOptions None { get; } = new(false, false, false, false);
}

/// <summary>
/// 流式正则脱敏：手机号、公网 IP、IMEI / OAID(UUID)、Bearer Token。
/// 采用逐行流式处理，避免大文件整体载入内存。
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
        if (options.PublicIps)
            text = Ipv4.Replace(text, m => IsPublicIp(m.Value) ? "[IP]" : m.Value);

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

    private static bool IsPublicIp(string value)
    {
        if (!IPAddress.TryParse(value, out var ip))
            return false;
        if (IPAddress.IsLoopback(ip))
            return false;
        var bytes = ip.GetAddressBytes();
        if (bytes.Length != 4)
            return false;
        // 私有/保留段不脱敏
        if (bytes[0] == 10) return false;
        if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return false;
        if (bytes[0] == 192 && bytes[1] == 168) return false;
        if (bytes[0] == 169 && bytes[1] == 254) return false;
        if (bytes[0] == 0 || bytes[0] >= 224) return false;
        return true;
    }
}
