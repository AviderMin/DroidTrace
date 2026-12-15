using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DroidTrace.Core.Capture;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Core.Packager;

/// <summary>归档内单个文件的结构化元数据。</summary>
public sealed record ManifestFile(string Path, long SizeBytes, string Sha256);

/// <summary>manifest.json 的根结构（便于配套工具 / CI 解析）。</summary>
public sealed record CaptureManifest
{
    public int SchemaVersion { get; init; } = 1;
    public string ToolName { get; init; } = "DroidTrace";
    public string AppVersion { get; init; } = ManifestBuilder.ResolveAppVersion();
    public DeviceSummary? Device { get; init; }
    public string Mode { get; init; } = "ADB";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset StoppedAt { get; init; }
    public IReadOnlyList<string> Capabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<JobResult> Jobs { get; init; } = Array.Empty<JobResult>();
    public IReadOnlyList<ManifestFile> Files { get; init; } = Array.Empty<ManifestFile>();
}

/// <summary>manifest.json 构建与序列化。</summary>
public static class ManifestBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static CaptureManifest Build(
        DeviceSummary? device,
        CaptureMode mode,
        DateTimeOffset startedAt,
        DateTimeOffset stoppedAt,
        IEnumerable<Capability> capabilities,
        IEnumerable<ManifestFile> files,
        IEnumerable<JobResult>? jobs = null)
    {
        return new CaptureManifest
        {
            Device = device,
            Mode = mode.Badge(),
            StartedAt = startedAt,
            StoppedAt = stoppedAt,
            Capabilities = capabilities.Select(c => c.ToString()).ToArray(),
            Jobs = jobs?.ToArray() ?? Array.Empty<JobResult>(),
            Files = files.ToArray(),
        };
    }

    /// <summary>为磁盘文件计算大小与 SHA256（流式，不整体载入内存）。</summary>
    public static async Task<ManifestFile> DescribeFileAsync(string relativePath, string fullPath, CancellationToken ct = default)
    {
        var rel = relativePath.Replace('\\', '/');
        await using var stream = File.OpenRead(fullPath);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return new ManifestFile(rel, stream.Length, Convert.ToHexString(hash).ToLowerInvariant());
    }

    public static string Serialize(CaptureManifest manifest) => JsonSerializer.Serialize(manifest, JsonOptions);

    internal static string ResolveAppVersion()
    {
        var asm = typeof(ManifestBuilder).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        var ver = asm.GetName().Version;
        return ver is not null ? ver.ToString(3) : "0.1.4";
    }
}
