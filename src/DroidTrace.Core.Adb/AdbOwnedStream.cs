namespace DroidTrace.Core.Adb;

/// <summary>
/// 包裹 transport 套接字的只读流，Dispose 时连同底层 TCP 连接一起关闭，
/// 用于 exec-out 这类"一次一条命令"的流式读取。
/// </summary>
internal sealed class AdbOwnedStream : Stream
{
    private readonly Stream _inner;
    private readonly IDisposable _owner;
    private bool _disposed;

    public AdbOwnedStream(Stream inner, IDisposable owner)
    {
        _inner = inner;
        _owner = owner;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _disposed = true;
            try { _inner.Dispose(); } catch { /* 关闭竞态忽略 */ }
            try { _owner.Dispose(); } catch { /* 关闭竞态忽略 */ }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            try { await _inner.DisposeAsync().ConfigureAwait(false); } catch { }
            _owner.Dispose();
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
