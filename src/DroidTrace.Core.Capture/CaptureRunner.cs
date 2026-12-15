using System.Diagnostics;
using System.Formats.Tar;
using System.Text;
using System.Text.RegularExpressions;
using DroidTrace.Core.Adb;
using DroidTrace.Core.Privilege;

namespace DroidTrace.Core.Capture;

/// <summary>采集进度快照。</summary>
public sealed record CaptureProgress(string JobId, long BytesWritten);

/// <summary>
/// 执行 <see cref="CapturePlan"/>：把各来源流经 Channel 管线落盘到工作目录，并记录每个任务的
/// 结构化执行结果。exec 命令（如 logcat）为持续流，直到取消才结束；一次性命令自然结束。
/// 单个任务失败不拖垮其他任务；失败/空任务不留误导性的 0 字节占位。
/// </summary>
public sealed class CaptureRunner
{
    private readonly AdbClient _client;
    private readonly int _transportId;
    private readonly string _workDir;
    private readonly IShizukuBridge? _bridge;
    private readonly List<JobResult> _results = new();
    // 设备文件名白名单，杜绝把任意内容拼进 su -c 造成命令注入
    private static readonly Regex SafeDeviceName = new(@"^[A-Za-z0-9._-]+$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    public CaptureRunner(AdbClient client, int transportId, string workDir, IShizukuBridge? bridge = null)
    {
        _client = client;
        _transportId = transportId;
        _workDir = workDir;
        _bridge = bridge;
    }

    /// <summary>本次采集各任务的执行结果。</summary>
    public IReadOnlyList<JobResult> Results
    {
        get { lock (_results) return _results.ToArray(); }
    }

    public async Task RunAsync(
        CapturePlan plan,
        IProgress<CaptureProgress>? progress = null,
        CancellationToken ct = default)
    {
        lock (_results) _results.Clear();
        var tasks = plan.Jobs.Select(job => RunJobSafeAsync(job, progress, ct)).ToArray();
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
    }

    private async Task<JobResult> RunJobSafeAsync(CaptureJob job, IProgress<CaptureProgress>? progress, CancellationToken ct)
    {
        JobResult result;
        try
        {
            result = await RunJobAsync(job, progress, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = new JobResult(job.Id, JobStatus.Failed, 0, 0, ex.Message);
        }
        lock (_results) _results.Add(result);
        return result;
    }

    private async Task<JobResult> RunJobAsync(CaptureJob job, IProgress<CaptureProgress>? progress, CancellationToken ct)
    {
        if (job.Source is ShizukuCall && _bridge is null)
            return new JobResult(job.Id, JobStatus.Skipped, 0, 0, "未提供 Shizuku 桥接");

        var sw = Stopwatch.StartNew();
        var targetPath = Path.Combine(_workDir, job.RelativePath);
        long bytes = 0;
        var failed = false;
        string? error = null;
        ChannelFileWriter? writer = null;
        StreamSink? sink = null;

        try
        {
            if (job.Source is TarExtractCommand tar)
            {
                bytes = await ExtractTarAsync(tar, ct).ConfigureAwait(false);
            }
            else
            {
                writer = new ChannelFileWriter(targetPath);
                sink = new StreamSink(writer, job.Id, progress);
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
                        var stream = await _bridge!.InvokeAsync(call.Method, call.Args, ct).ConfigureAwait(false);
                        await using (stream.ConfigureAwait(false))
                            await PumpAsync(stream, sink, job.Filter, ct).ConfigureAwait(false);
                        break;
                    }
                    case PerfStreamCommand perf:
                    {
                        var cmd = PerfSamplerScript.BuildStreamCommand(perf.UseRoot, perf.IntervalSeconds);
                        var stream = await _client.ExecOutAsync(_transportId, cmd, ct).ConfigureAwait(false);
                        await using (stream.ConfigureAwait(false))
                        await using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
                            await PumpPerfStreamAsync(stream, sink, ct).ConfigureAwait(false);
                        break;
                    }
                    default:
                        throw new NotSupportedException($"未知采集来源: {job.Source.GetType().Name}");
                }
                await writer.CompleteAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 停止信号：保留已落盘的部分
        }
        catch (Exception ex)
        {
            failed = true;
            error = ex.Message;
        }
        finally
        {
            if (writer is not null)
            {
                try { await writer.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            }
        }

        if (!failed && sink is not null)
        {
            // 以实际落盘长度为准（入队字节数不等于真正写入文件的字节数）
            try { bytes = new FileInfo(targetPath).Length; }
            catch { bytes = 0; }
        }

        var status = failed ? JobStatus.Failed : (bytes > 0 ? JobStatus.Succeeded : JobStatus.Empty);
        sw.Stop();

        // 后处理：失败/空任务不留误导性 0 字节空文件
        if (job.Source is not TarExtractCommand)
        {
            try
            {
                if (status == JobStatus.Failed)
                {
                    if (File.Exists(targetPath) && new FileInfo(targetPath).Length == 0)
                        File.Delete(targetPath);
                }
                else if (status == JobStatus.Empty)
                {
                    var dir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(targetPath,
                        $"# DroidTrace: 采集为空 (0 bytes)\n{(error is null ? string.Empty : error + "\n")}", ct)
                        .ConfigureAwait(false);
                }
            }
            catch { /* 后处理失败不影响结果 */ }
        }

        return new JobResult(job.Id, status, bytes, sw.ElapsedMilliseconds, error);
    }

    /// <summary>Root 专属目录：exec-out 执行 su tar 流，PC 端用 TarReader 解包到工作目录。</summary>
    private async Task<long> ExtractTarAsync(TarExtractCommand tar, CancellationToken ct)
    {
        var dir = Path.Combine(_workDir, tar.ExtractDir);
        Directory.CreateDirectory(dir);
        long total = 0;

        try
        {
            var command = $"su -c \"cd {tar.DeviceDir} && tar -cf - .\"";
            var stream = await _client.ExecOutAsync(_transportId, command, ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var reader = new TarReader(stream, leaveOpen: false);
                var fullDir = Path.GetFullPath(dir);
                TarEntry? entry;
                while ((entry = await reader.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false)) is not null)
                {
                    if (entry.EntryType == TarEntryType.Directory)
                        continue;
                    // 保留相对目录结构，避免同名文件被扁平化覆盖
                    var safeRelative = NormalizeTarEntryName(entry.Name);
                    if (safeRelative is null)
                        continue;
                    var fullDest = Path.GetFullPath(Path.Combine(dir, safeRelative));
                    // 防路径穿越：解包目标必须仍在工作目录内
                    if (!fullDest.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        continue;
                    var parent = Path.GetDirectoryName(fullDest);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);
                    // 目标已存在则追加序号，避免覆盖
                    if (File.Exists(fullDest))
                        fullDest = NextAvailablePath(fullDest);
                    await using var fs = File.Create(fullDest);
                    if (entry.DataStream is not null)
                        await entry.DataStream.CopyToAsync(fs, ct).ConfigureAwait(false);
                    total += fs.Length;
                }
            }
        }
        catch (Exception) when (total == 0)
        {
            // 设备无 tar 时降级为逐文件拉取（单文件，禁止 cat 混拼）
            total = await FallbackExtractAsync(tar, dir, ct).ConfigureAwait(false);
        }

        if (total == 0)
            throw new AdbException($"tar 提取失败或为空: {tar.DeviceDir}");
        return total;
    }

    private async Task<long> FallbackExtractAsync(TarExtractCommand tar, string dir, CancellationToken ct)
    {
        long total = 0;
        try
        {
            var list = await _client.ShellAsync(_transportId, $"su -c \"ls -1 {tar.DeviceDir}\"", ct).ConfigureAwait(false);
            foreach (var raw in list.Split('\n'))
            {
                var name = raw.Trim();
                // 白名单校验 + 跳过含换行/路径分隔符的名称，杜绝命令注入
                if (name.Length == 0 || name.Contains('\n') || name.Contains('\r')
                    || name.Contains('/') || name.StartsWith('.') || !SafeDeviceName.IsMatch(name))
                    continue;
                try
                {
                    var remotePath = $"{tar.DeviceDir}/{name}";
                    var stream = await _client.ExecOutAsync(_transportId, $"su -c \"cat {ShellSingleQuote(remotePath)}\"", ct).ConfigureAwait(false);
                    var dest = Path.Combine(dir, name);
                    await using (stream.ConfigureAwait(false))
                    {
                        await using var fs = File.Create(dest);
                        await stream.CopyToAsync(fs, ct).ConfigureAwait(false);
                        total += fs.Length;
                    }
                }
                catch { /* 单文件失败忽略 */ }
            }
        }
        catch { /* 目录不可读 */ }
        return total;
    }

    /// <summary>把 tar 条目名规范化为安全的相对路径；含 . / .. 或空段则返回 null 跳过。</summary>
    private static string? NormalizeTarEntryName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        var rel = name.Replace('\\', '/');
        // 兼容 tar -cf - . 产生的 "./" 前缀
        while (rel.StartsWith("./", StringComparison.Ordinal))
            rel = rel[2..];
        rel = rel.TrimStart('/');
        var parts = rel.Split('/');
        var segs = new List<string>(parts.Length);
        foreach (var p in parts)
        {
            if (p.Length == 0 || p is "." or "..")
                return null;
            segs.Add(p);
        }
        return segs.Count == 0 ? null : string.Join('/', segs);
    }

    /// <summary>目标已存在时在同目录追加 (n) 序号，返回可用路径。</summary>
    private static string NextAvailablePath(string path)
    {
        var parent = Path.GetDirectoryName(path) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(parent, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    /// <summary>POSIX 单引号转义：内部单引号替换为 '\''，整体用单引号包裹。</summary>
    private static string ShellSingleQuote(string value)
        => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static async Task PumpPerfStreamAsync(Stream source, StreamSink sink, CancellationToken ct)
    {
        using var reader = new StreamReader(source, Encoding.UTF8, false, 8 * 1024, leaveOpen: true);
        long seq = 0;
        DateTimeOffset? origin = null;
        var headerWritten = false;

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
                break;

            var sample = PerfMetricsParser.ParseLine(line, seq + 1);
            if (sample is null)
                continue;

            seq++;
            origin ??= sample.Timestamp;
            if (!headerWritten)
            {
                await sink.WriteAsync(Encoding.UTF8.GetBytes(PerfMetricsCsv.Header + "\n"), ct).ConfigureAwait(false);
                headerWritten = true;
            }

            var row = PerfMetricsCsv.FormatRow(sample, origin.Value) + "\n";
            await sink.WriteAsync(Encoding.UTF8.GetBytes(row), ct).ConfigureAwait(false);
        }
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

    public long Written => _written;

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
    {
        await _writer.EnqueueAsync(data, ct).ConfigureAwait(false);
        _written += data.Length;
        _progress?.Report(new CaptureProgress(_jobId, _written));
    }
}
