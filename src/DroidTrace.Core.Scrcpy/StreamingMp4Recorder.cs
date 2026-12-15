using System.Buffers.Binary;
using System.Text;

namespace DroidTrace.Core.Scrcpy;

/// <summary>
/// 流式 MP4 录制器：实现 <see cref="IVideoFrameSink"/>，边接收帧边写入 mdat，
/// 结束时回填 mdat 大小并追加 moov，避免长时间录制把全部帧驻留内存。
/// 需要可 Seek 的输出流（如 <see cref="FileStream"/>）。
/// 说明：mdat 大小用 32 位字段，单次录像上限约 4GB（超出请分段）。
/// </summary>
public sealed class StreamingMp4Recorder : IVideoFrameSink
{
    private readonly Stream _output;
    private readonly Mp4Codec _codec;
    private readonly ushort _width;
    private readonly ushort _height;
    private readonly int _timescale;

    private readonly List<int> _sizes = new();
    private readonly List<long> _pts = new();
    private readonly List<bool> _keys = new();

    private byte[]? _sampleEntry;
    private long _mdatSizePos;
    private uint _firstSampleOffset;
    private bool _started;
    private bool _completed;

    public StreamingMp4Recorder(Stream output, Mp4Codec codec, ushort width = 0, ushort height = 0, int timescale = 1_000_000)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanSeek)
            throw new ArgumentException("流式 MP4 录制需要可 Seek 的输出流（如 FileStream）。", nameof(output));
        if (timescale <= 0)
            throw new ArgumentOutOfRangeException(nameof(timescale));

        _output = output;
        _codec = codec;
        _width = width;
        _height = height;
        _timescale = timescale;
    }

    public void OnCodecConfig(byte[] annexBConfig)
    {
        if (_started)
            return; // 已有配置，忽略重复

        _sampleEntry = Mp4Muxer.BuildSampleEntry(_codec, annexBConfig, _width, _height);
        var ftyp = Mp4Muxer.BuildFtyp();
        _output.Write(ftyp, 0, ftyp.Length);
        _mdatSizePos = _output.Position;
        WriteU32(_output, 0);        // 占位，完成时回填
        WriteFourCc(_output, "mdat");
        _firstSampleOffset = (uint)(_mdatSizePos + 8);
        _started = true;
    }

    public void OnFrame(VideoFrame frame)
    {
        if (!_started)
            throw new InvalidOperationException("尚未收到编解码配置(config)帧，无法写入视频帧。");

        var avcc = AnnexB.ToAvccSample(AnnexB.SplitNalUnits(frame.AnnexBPayload));
        _output.Write(avcc, 0, avcc.Length);
        _sizes.Add(avcc.Length);
        _pts.Add(frame.PtsMicros);
        _keys.Add(frame.IsKeyFrame);
    }

    /// <summary>完成录制：回填 mdat 大小并写入 moov。至少需要 1 帧。</summary>
    public void Complete()
    {
        if (_completed)
            return;
        _completed = true;

        if (!_started || _sampleEntry is null || _sizes.Count == 0)
            throw new InvalidOperationException("没有可完成的录像内容（缺少 config 或帧）。");

        var endPos = _output.Position;
        var mdatSize = endPos - _mdatSizePos;
        if (mdatSize > uint.MaxValue)
            throw new InvalidOperationException("单次录像过大（mdat > 4GB），请分段录制。");

        _output.Seek(_mdatSizePos, SeekOrigin.Begin);
        WriteU32(_output, (uint)mdatSize);
        _output.Seek(endPos, SeekOrigin.Begin);

        var (deltas, total) = Mp4Muxer.BuildTiming(_pts, _timescale);
        var moov = Mp4Muxer.BuildMoov(
            _sampleEntry, _sizes.ToArray(), deltas, _keys.ToArray(),
            total, _timescale, _width, _height, _firstSampleOffset);
        _output.Write(moov, 0, moov.Length);
        _output.Flush();
    }

    public ValueTask DisposeAsync()
    {
        try { Complete(); } catch { /* Dispose 阶段尽力而为 */ }
        return ValueTask.CompletedTask;
    }

    private static void WriteU32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        s.Write(b);
    }

    private static void WriteFourCc(Stream s, string fourcc) => s.Write(Encoding.ASCII.GetBytes(fourcc));
}
