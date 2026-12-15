using System.Text.RegularExpressions;

namespace DroidTrace.Core.Capture;

public enum AnomalyKind
{
    FatalException,
    Anr,
    NativeCrash,
    Tombstone,
}

public sealed record AnomalyHit(AnomalyKind Kind, string Line);

/// <summary>实时异常扫描：FATAL EXCEPTION / ANR in / Fatal signal / Tombstone。</summary>
public sealed class AnomalyWatcher
{
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromSeconds(1);

    private static readonly (AnomalyKind Kind, Regex Pattern)[] Patterns =
    {
        (AnomalyKind.FatalException, new Regex(@"FATAL EXCEPTION", RegexOptions.Compiled | RegexOptions.IgnoreCase, PatternTimeout)),
        (AnomalyKind.Anr, new Regex(@"ANR in ", RegexOptions.Compiled | RegexOptions.IgnoreCase, PatternTimeout)),
        (AnomalyKind.NativeCrash, new Regex(@"Fatal signal \d+", RegexOptions.Compiled | RegexOptions.IgnoreCase, PatternTimeout)),
        // 收紧 tombstone：仅匹配真正的崩溃特征，避免把含 "tombstone" 字样的正常日志误报
        (AnomalyKind.Tombstone, new Regex(
            @"\*\*\* \*\*\* \*\*\*" +   // tombstone 崩溃横幅
            @"|>>> " +                   // debuggerd / 崩溃转储头
            @"|^\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}\.\d+\s+\d+\s+\d+\s+F\s+\S*tombstoned", // level=F 且 tag 含 tombstoned
            RegexOptions.Compiled | RegexOptions.IgnoreCase, PatternTimeout)),
    };

    private long _totalHits;

    public long TotalHits => Interlocked.Read(ref _totalHits);

    /// <summary>扫描单行，返回命中的异常（通常 0 或 1 条）。</summary>
    public IReadOnlyList<AnomalyHit> Scan(string line)
    {
        if (string.IsNullOrEmpty(line))
            return Array.Empty<AnomalyHit>();

        List<AnomalyHit>? hits = null;
        foreach (var (kind, pattern) in Patterns)
        {
            bool isMatch;
            try
            {
                isMatch = pattern.IsMatch(line);
            }
            catch (RegexMatchTimeoutException)
            {
                // 单条正则超时视为该模式不命中，继续扫描下一个模式
                continue;
            }

            if (isMatch)
            {
                (hits ??= new List<AnomalyHit>()).Add(new AnomalyHit(kind, line));
                Interlocked.Increment(ref _totalHits);
            }
        }
        return (IReadOnlyList<AnomalyHit>?)hits ?? Array.Empty<AnomalyHit>();
    }
}
