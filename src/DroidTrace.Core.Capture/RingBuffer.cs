namespace DroidTrace.Core.Capture;

/// <summary>固定容量、线程安全的环形缓冲，仅常驻最新 N 条，避免海量日志撑爆内存。</summary>
public sealed class RingBuffer<T>
{
    private readonly T[] _buffer;
    private readonly object _gate = new();
    private int _start;
    private int _count;

    public RingBuffer(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "容量必须为正。");
        _buffer = new T[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count
    {
        get { lock (_gate) return _count; }
    }

    public void Add(T item)
    {
        lock (_gate)
        {
            if (_count < _buffer.Length)
            {
                _buffer[(_start + _count) % _buffer.Length] = item;
                _count++;
            }
            else
            {
                _buffer[_start] = item;
                _start = (_start + 1) % _buffer.Length;
            }
        }
    }

    /// <summary>按时间顺序快照当前内容。</summary>
    public T[] Snapshot()
    {
        lock (_gate)
        {
            var result = new T[_count];
            for (var i = 0; i < _count; i++)
                result[i] = _buffer[(_start + i) % _buffer.Length];
            return result;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _start = 0;
            _count = 0;
        }
    }
}
