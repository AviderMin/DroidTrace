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
    public static Task<ManifestFile> DescribeFileAsync(string relativePath, string fullPath, CancellationToken ct = default)
        => DescribeFileAsync(relativePath, fullPath, null, ct);

    /// <summary>
    /// 计算文件在"归档后的实际内容"上的大小与 SHA256。若该文件会被打包器脱敏
    /// （文本且脱敏开启），先按与 <see cref="ZipPackager"/> 完全相同的流式脱敏再计算，
    /// 从而保证 manifest 记录与 ZIP 内条目一致。
    /// </summary>
    public static async Task<ManifestFile> DescribeFileAsync(
        string relativePath,
        string fullPath,
        RedactionOptions? redaction,
        CancellationToken ct = default)
    {
        var rel = relativePath.Replace('\\', '/');

        if (redaction is not null && !redaction.IsNoOp && ZipPackager.IsTextContent(relativePath))
        {
            await using var src = File.OpenRead(fullPath);
            using var sink = new HashingSink();
            await Redactor.RedactStreamAsync(src, sink, redaction, ct).ConfigureAwait(false);
            return new ManifestFile(rel, sink.BytesWritten, Convert.ToHexString(sink.GetHashAndReset()).ToLowerInvariant());
        }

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
        return ver is not null ? ver.ToString(3) : "0.1.0";
    }

    /// <summary>只写不读的接收器：一边累计 SHA256，一边统计字节数，不驻留内容。</summary>
    private sealed class HashingSink : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public long BytesWritten { get; private set; }

        public byte[] GetHashAndReset() => _hash.GetHashAndReset();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position { get => BytesWritten; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _hash.AppendData(buffer, offset, count);
            BytesWritten += count;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hash.AppendData(buffer.Span);
            BytesWritten += buffer.Length;
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _hash.Dispose();
            base.Dispose(disposing);
        }
    }
}
