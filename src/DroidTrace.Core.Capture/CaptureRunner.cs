using System.Text;
using DroidTrace.Core.Adb;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Core.Capture;

/// <summary>采集进度快照。</summary>
public sealed record CaptureProgress(string JobId, long BytesWritten);

/// <summary>
/// 执行 <see cref="CapturePlan"/>：把各来源流经 Channel 管线落盘到工作目录。
/// exec-out 命令（如 logcat）为持续流，直到取消才结束；一次性命令自然结束。
/// </summary>
public sealed class CaptureRunner
{
    private readonly AdbClient _client;
    private readonly int _transportId;
    private readonly string _workDir;
    private readonly IShizukuBridge? _bridge;

    public CaptureRunner(AdbClient client, int transportId, string workDir, IShizukuBridge? bridge = null)
    {
        _client = client;
        _transportId = transportId;
        _workDir = workDir;
        _bridge = bridge;
    }

    public async Task RunAsync(
        CapturePlan plan,
        IProgress<CaptureProgress>? progress = null,
        CancellationToken ct = default)
    {
        var tasks = plan.Jobs.Select(job => RunJobAsync(job, progress, ct)).ToArray();
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
    }

    private async Task RunJobAsync(CaptureJob job, IProgress<CaptureProgress>? progress, CancellationToken ct)
    {
        var targetPath = System.IO.Path.Combine(_workDir, job.RelativePath);
        await using var writer = new ChannelFileWriter(targetPath);
        var sink = new StreamSink(writer, job.Id, progress);

        switch (job.Source)
        {
            case ExecOutCommand exec:
            {
                var stream = await _client.ExecOutAsync(_transportId, exec.Command, ct).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                    await PumpAsync(stream, sink, job.Filter, ct).ConfigureAwait(false);
                break;
            }
            case ShellCommand shell:
            {
                var text = await _client.ShellAsync(_transportId, shell.Command, ct).ConfigureAwait(false);
                await WriteTextAsync(text, sink, job.Filter, ct).ConfigureAwait(false);
                break;
            }
            case ShizukuCall call:
            {
                if (_bridge is null)
                    throw new InvalidOperationException($"任务 {job.Id} 需要 Shizuku 桥接，但未提供。");
                var stream = await _bridge.InvokeAsync(call.Method, call.Args, ct).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                    await PumpAsync(stream, sink, job.Filter, ct).ConfigureAwait(false);
                break;
            }
            default:
                throw new NotSupportedException($"未知采集来源: {job.Source.GetType().Name}");
        }

        await writer.CompleteAsync().ConfigureAwait(false);
    }

    private static async Task PumpAsync(Stream source, StreamSink sink, CaptureFilter filter, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        if (filter == CaptureFilter.None)
        {
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                await sink.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            return;
        }

        // 过滤模式按行读取
        using var reader = new StreamReader(source, Encoding.UTF8, false, 16 * 1024, leaveOpen: true);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (PassesFilter(line, filter))
                await sink.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).ConfigureAwait(false);
        }
    }

    private static async Task WriteTextAsync(string text, StreamSink sink, CaptureFilter filter, CancellationToken ct)
    {
        if (filter == CaptureFilter.None)
        {
            await sink.WriteAsync(Encoding.UTF8.GetBytes(text), ct).ConfigureAwait(false);
            return;
        }
        foreach (var line in text.Split('\n'))
        {
            if (PassesFilter(line, filter))
                await sink.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).ConfigureAwait(false);
        }
    }

    private static bool PassesFilter(string line, CaptureFilter filter) => filter switch
    {
        CaptureFilter.Crash => line.Contains("FATAL EXCEPTION", StringComparison.OrdinalIgnoreCase)
                               || line.Contains("ANR in", StringComparison.OrdinalIgnoreCase)
                               || line.Contains("Fatal signal", StringComparison.OrdinalIgnoreCase),
        CaptureFilter.SelinuxAvc => line.Contains("avc:", StringComparison.OrdinalIgnoreCase),
        _ => true,
    };
}

/// <summary>轻量的流包装，统计写入字节并回调进度。</summary>
internal sealed class StreamSink
{
    private readonly ChannelFileWriter _writer;
    private readonly string _jobId;
    private readonly IProgress<CaptureProgress>? _progress;
    private long _written;

    public StreamSink(ChannelFileWriter writer, string jobId, IProgress<CaptureProgress>? progress)
    {
        _writer = writer;
        _jobId = jobId;
        _progress = progress;
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        await _writer.EnqueueAsync(data, ct).ConfigureAwait(false);
        _written += data.Length;
        _progress?.Report(new CaptureProgress(_jobId, _written));
    }
}
