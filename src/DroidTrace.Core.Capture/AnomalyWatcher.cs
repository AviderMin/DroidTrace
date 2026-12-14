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
    private static readonly (AnomalyKind Kind, Regex Pattern)[] Patterns =
    {
        (AnomalyKind.FatalException, new Regex(@"FATAL EXCEPTION", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        (AnomalyKind.Anr, new Regex(@"ANR in ", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        (AnomalyKind.NativeCrash, new Regex(@"Fatal signal \d+", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        (AnomalyKind.Tombstone, new Regex(@"\b(tombstone|tombstoned)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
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
            if (pattern.IsMatch(line))
            {
                (hits ??= new List<AnomalyHit>()).Add(new AnomalyHit(kind, line));
                Interlocked.Increment(ref _totalHits);
            }
        }
        return (IReadOnlyList<AnomalyHit>?)hits ?? Array.Empty<AnomalyHit>();
    }
}
