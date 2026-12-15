using System.Threading.Channels;

namespace DroidTrace.Core.Capture;

/// <summary>
/// 有界 Channel 生产者-消费者管线：采集线程把字节块写入 Channel，
/// 后台单一消费者顺序落盘，杜绝海量日志撑爆内存。容量满时施加背压而非丢数据。
/// </summary>
public sealed class ChannelFileWriter : IAsyncDisposable
{
    private readonly Channel<byte[]> _channel;
    private readonly FileStream _file;
    private readonly Task _pump;
    private Exception? _fault;

    public ChannelFileWriter(string path, int capacityChunks = 256)
    {
        Path = System.IO.Path.GetFullPath(path);
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        _file = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);
        _channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(capacityChunks)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
        _pump = PumpAsync();
    }

    public string Path { get; }

    public ValueTask EnqueueAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
        => _channel.Writer.WriteAsync(data.ToArray(), ct);

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var chunk in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
                await _file.WriteAsync(chunk).ConfigureAwait(false);
            await _file.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 落盘异常：记录并带异常完成 Channel，让生产者解除阻塞并知悉失败
            _fault = ex;
            _channel.Writer.TryComplete(ex);
            return;
        }
        _channel.Writer.TryComplete();
    }

    /// <summary>结束写入并等待全部落盘。</summary>
    public async Task CompleteAsync()
    {
        _channel.Writer.TryComplete();
        await _pump.ConfigureAwait(false);
        if (_fault is not null)
            throw _fault;
        await _file.FlushAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await CompleteAsync().ConfigureAwait(false);
        }
        finally
        {
            // 即使 CompleteAsync 抛出，也必须释放文件句柄
            await _file.DisposeAsync().ConfigureAwait(false);
        }
    }
}
