using System.Buffers.Binary;
using System.Text;

namespace DroidTrace.Core.Adb;

/// <summary>sync 列表/文件项。</summary>
public sealed record SyncEntry(uint Mode, long Size, DateTimeOffset Modified, string Name);

/// <summary>
/// 原生 ADB sync 子协议客户端：在已通过 host:transport-id 选定的连接上发送 "sync:" 后使用。
/// 帧格式：4 字节 ASCII 指令 + 4 字节小端 uint32 长度（与主协议 4 位十六进制不同）。
/// 支持 SEND（推送，mode 可为 0100644/0100755）、RECV（拉取单文件）、LIST（DENT 列表）。
/// </summary>
public sealed class AdbSyncClient : IAsyncDisposable
{
    public const uint Mode0644 = 0x81A4; // 0100644
    public const uint Mode0755 = 0x81ED; // 0100755
    private const int MaxDataChunk = 64 * 1024;
    private const int MaxNameLength = 4096;
    private const int MaxFailReasonBytes = 512;

    private readonly Stream _stream;
    private readonly object? _owner;

    public AdbSyncClient(Stream stream, object? owner = null)
    {
        _stream = stream;
        _owner = owner;
    }

    private static byte[] Header(string id, uint length)
    {
        var buffer = new byte[8];
        Encoding.ASCII.GetBytes(id, 0, 4, buffer, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), length);
        return buffer;
    }

    private async Task WriteHeaderAsync(string id, uint length, CancellationToken ct)
        => await _stream.WriteAsync(Header(id, length), ct).ConfigureAwait(false);

    private async Task WriteFrameAsync(string id, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        await _stream.WriteAsync(Header(id, (uint)payload.Length), ct).ConfigureAwait(false);
        if (payload.Length > 0)
            await _stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private async Task<(string Id, int Length)> ReadHeaderAsync(CancellationToken ct)
    {
        var buffer = new byte[8];
        await _stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        var id = Encoding.ASCII.GetString(buffer, 0, 4);
        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4));
        // uint32 转 int 后为负说明长度超出上限；DATA 负载上限 64KB，避免对损坏帧巨量分配。
        if (length < 0)
            throw new AdbException($"sync 帧 '{id}' 长度非法: {length}");
        if (id == "DATA" && length > MaxDataChunk)
            throw new AdbException($"sync DATA 帧超出上限: {length} 字节");
        return (id, length);
    }

    private async Task<string> ReadStatusAsync(CancellationToken ct)
    {
        var buffer = new byte[4];
        await _stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
        var status = Encoding.ASCII.GetString(buffer);
        if (status == "FAIL")
            throw new AdbException("sync 操作失败(FAIL)");
        return status;
    }

    /// <summary>推送本地流到设备路径。</summary>
    public async Task SendAsync(
        string remotePath,
        Stream content,
        uint mode = Mode0644,
        DateTimeOffset? mtime = null,
        CancellationToken ct = default)
    {
        var spec = Encoding.UTF8.GetBytes($"{remotePath},{mode}");
        await WriteFrameAsync("SEND", spec, ct).ConfigureAwait(false);

        var buffer = new byte[MaxDataChunk];
        int read;
        while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            await WriteFrameAsync("DATA", buffer.AsMemory(0, read), ct).ConfigureAwait(false);

        // DONE 的长度字段承载 mtime
        var mtimeSeconds = (uint)(mtime ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        await WriteHeaderAsync("DONE", mtimeSeconds, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
        await ReadStatusAsync(ct).ConfigureAwait(false);
    }

    /// <summary>拉取设备单文件到本地流，返回字节数。</summary>
    public async Task<long> RecvAsync(string remotePath, Stream output, CancellationToken ct = default)
    {
        var spec = Encoding.UTF8.GetBytes(remotePath);
        await WriteFrameAsync("RECV", spec, ct).ConfigureAwait(false);

        long total = 0;
        while (true)
        {
            var (id, length) = await ReadHeaderAsync(ct).ConfigureAwait(false);
            if (id == "DATA")
            {
                if (length > 0)
                {
                    var buffer = new byte[length];
                    await _stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
                    await output.WriteAsync(buffer, ct).ConfigureAwait(false);
                    total += length;
                }
            }
            else if (id == "DONE")
            {
                break;
            }
            else if (id == "FAIL")
            {
                var reason = await ReadFailReasonAsync(length, ct).ConfigureAwait(false);
                throw new AdbException(string.IsNullOrEmpty(reason) ? "sync RECV 失败(FAIL)" : $"sync RECV 失败(FAIL): {reason}");
            }
            else
            {
                throw new AdbException($"sync RECV 未知帧 '{id}'");
            }
        }
        return total;
    }

    /// <summary>列出设备目录，解析 DENT 列表直到 DONE。</summary>
    public async Task<IReadOnlyList<SyncEntry>> ListAsync(string remotePath, CancellationToken ct = default)
    {
        var spec = Encoding.UTF8.GetBytes(remotePath);
        await WriteFrameAsync("LIST", spec, ct).ConfigureAwait(false);

        var entries = new List<SyncEntry>();
        while (true)
        {
            // DENT 布局：id(4) + mode(4) + size(4) + time(4) + namelen(4) + name(namelen)。
            // ReadHeaderAsync 读到的 8 字节即 id + mode；DONE 亦为完整 20 字节帧，需额外补读。
            var (id, mode) = await ReadHeaderAsync(ct).ConfigureAwait(false);
            if (id == "DENT")
            {
                var tail = new byte[12];
                await _stream.ReadExactlyAsync(tail, ct).ConfigureAwait(false);
                var size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(0));
                var time = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(4));
                var namelen = (int)BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(8));
                if (namelen < 0 || namelen > MaxNameLength)
                    throw new AdbException($"sync DENT 名称长度非法: {namelen}");
                var name = string.Empty;
                if (namelen > 0)
                {
                    var nameBytes = new byte[namelen];
                    await _stream.ReadExactlyAsync(nameBytes, ct).ConfigureAwait(false);
                    name = Encoding.UTF8.GetString(nameBytes).TrimEnd('\0');
                }
                entries.Add(new SyncEntry((uint)mode, size, DateTimeOffset.FromUnixTimeSeconds(time), name));
            }
            else if (id == "DONE")
            {
                // LIST 的终止 DONE 是完整 20 字节 DENT 帧，ReadHeaderAsync 只读了前 8 字节，需再读掉 12 字节保持流对齐。
                await _stream.ReadExactlyAsync(new byte[12], ct).ConfigureAwait(false);
                break;
            }
            else if (id == "FAIL")
            {
                var reason = await ReadFailReasonAsync(mode, ct).ConfigureAwait(false);
                throw new AdbException(string.IsNullOrEmpty(reason) ? "sync LIST 失败(FAIL)" : $"sync LIST 失败(FAIL): {reason}");
            }
            else
            {
                throw new AdbException($"sync LIST 未知帧 '{id}'");
            }
        }
        return entries;
    }

    /// <summary>有界读取 FAIL 帧原因文本（最多 512 字节），既防巨量分配又保留设备端诊断信息。</summary>
    private async Task<string> ReadFailReasonAsync(int declaredLength, CancellationToken ct)
    {
        if (declaredLength <= 0)
            return string.Empty;
        var toRead = Math.Min(declaredLength, MaxFailReasonBytes);
        var buf = new byte[toRead];
        try
        {
            var n = await _stream.ReadAsync(buf.AsMemory(0, toRead), ct).ConfigureAwait(false);
            return n > 0 ? Encoding.UTF8.GetString(buf, 0, n).Trim('\0', '\r', '\n', ' ') : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await WriteHeaderAsync("QUIT", 0, CancellationToken.None).ConfigureAwait(false); await _stream.FlushAsync(CancellationToken.None).ConfigureAwait(false); }
        catch { /* 尽力而为 */ }

        switch (_owner)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
            default:
                await _stream.DisposeAsync().ConfigureAwait(false);
                break;
        }
    }
}
