using System.Text;

namespace DroidTrace.Core.Adb;

/// <summary>
/// 极简、零外部依赖的 ISO/IEC 18004 标准 QR Code 编码器（Byte Mode，EC Level M，Version 1~6）。
/// 专为 Android 11+ 无线调试扫码配对（<c>WIFI:T:ADB;S:...;P:...;;</c>）设计。
/// </summary>
public static class QrCodeEncoder
{
    private readonly record struct VersionSpec(
        int Version,
        int Size,
        int TotalDataCodewords,
        int EcPerBlock,
        int Blocks,
        int[] AlignCenters);

    // ISO/IEC 18004 Table 9 (EC Level M, Version 1..6)
    private static readonly VersionSpec[] Specs =
    [
        new(1, 21, 16, 10, 1, []),
        new(2, 25, 28, 16, 1, [6, 18]),
        new(3, 29, 44, 26, 1, [6, 22]),
        new(4, 33, 64, 18, 2, [6, 26]),
        new(5, 37, 86, 24, 2, [6, 30]),
        new(6, 41, 108, 16, 4, [6, 34]),
    ];

    /// <summary>构造 Android 11+ 官方无线调试配对二维码内容：<c>WIFI:T:ADB;S:&lt;service&gt;;P:&lt;password&gt;;;</c>。</summary>
    public static string BuildAdbPairingPayload(string serviceName, string password)
        => $"WIFI:T:ADB;S:{EscapeWifiField(serviceName)};P:{EscapeWifiField(password)};;";

    private static string EscapeWifiField(string value)
        => value.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace(":", "\\:");

    /// <summary>将文本编码为 <c>bool[size, size]</c> 二维码矩阵（true = 深色模块，不含四周白边静音区）。</summary>
    public static bool[,] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var payload = Encoding.UTF8.GetBytes(text);

        // Byte mode header: 4-bit mode(0100) + 8-bit length (Version 1..9) + payload + 4-bit terminator
        var neededDataBytes = (4 + 8 + payload.Length * 8 + 7) / 8;
        var spec = Specs.FirstOrDefault(s => s.TotalDataCodewords >= neededDataBytes);
        if (spec.Version == 0)
            throw new ArgumentException($"QR 内容过长（{payload.Length} 字节，上限 106 字节）。", nameof(text));

        var dataCodewords = BuildDataCodewords(payload, spec.TotalDataCodewords);
        var finalCodewords = InterleaveWithEcc(dataCodewords, spec);

        var size = spec.Size;
        var baseModules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(baseModules, isFunction, spec);
        PlaceCodewords(baseModules, isFunction, finalCodewords, size);

        // 评估全部 8 种标准掩码，选择惩罚分最低者确保扫码识别率最高
        bool[,]? best = null;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseModules.Clone();
            ApplyMask(candidate, isFunction, mask, size);
            DrawFormatBits(candidate, mask, size);
            var penalty = ComputePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                best = candidate;
            }
        }

        return best!;
    }

    private static byte[] BuildDataCodewords(byte[] payload, int totalDataCodewords)
    {
        var bits = new List<bool>(totalDataCodewords * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, payload.Length, 8); // Char count (Version 1..9)
        foreach (var b in payload)
            AppendBits(bits, b, 8);

        var capacityBits = totalDataCodewords * 8;
        var terminator = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminator);
        while (bits.Count % 8 != 0)
            bits.Add(false);

        var bytes = new byte[totalDataCodewords];
        var count = bits.Count / 8;
        for (var i = 0; i < count; i++)
        {
            byte val = 0;
            for (var b = 0; b < 8; b++)
                val = (byte)((val << 1) | (bits[i * 8 + b] ? 1 : 0));
            bytes[i] = val;
        }

        // 标准补齐字节 0xEC, 0x11 交替
        byte[] pad = [0xEC, 0x11];
        for (var i = count; i < totalDataCodewords; i++)
            bytes[i] = pad[(i - count) & 1];

        return bytes;
    }

    private static byte[] InterleaveWithEcc(byte[] data, VersionSpec spec)
    {
        var dataPerBlock = spec.TotalDataCodewords / spec.Blocks;
        var gen = BuildRsGenerator(spec.EcPerBlock);
        var dataBlocks = new byte[spec.Blocks][];
        var eccBlocks = new byte[spec.Blocks][];

        for (var b = 0; b < spec.Blocks; b++)
        {
            dataBlocks[b] = new byte[dataPerBlock];
            Array.Copy(data, b * dataPerBlock, dataBlocks[b], 0, dataPerBlock);
            eccBlocks[b] = ComputeRsRemainder(dataBlocks[b], gen);
        }

        var result = new byte[spec.TotalDataCodewords + spec.Blocks * spec.EcPerBlock];
        var pos = 0;
        for (var i = 0; i < dataPerBlock; i++)
        {
            for (var b = 0; b < spec.Blocks; b++)
                result[pos++] = dataBlocks[b][i];
        }
        for (var i = 0; i < spec.EcPerBlock; i++)
        {
            for (var b = 0; b < spec.Blocks; b++)
                result[pos++] = eccBlocks[b][i];
        }
        return result;
    }

    private static byte[] BuildRsGenerator(int degree)
    {
        var poly = new byte[degree];
        poly[degree - 1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                poly[j] = GfMul(poly[j], root);
                if (j + 1 < degree)
                    poly[j] ^= poly[j + 1];
            }
            root = GfMul(root, 0x02);
        }
        return poly;
    }

    private static byte[] ComputeRsRemainder(byte[] data, byte[] gen)
    {
        var rem = new byte[gen.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, rem.Length - 1);
            rem[^1] = 0;
            for (var j = 0; j < gen.Length; j++)
                rem[j] ^= GfMul(gen[j], factor);
        }
        return rem;
    }

    private static byte GfMul(byte x, byte y)
    {
        int z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static void DrawFunctionPatterns(bool[,] m, bool[,] fn, VersionSpec spec)
    {
        var size = spec.Size;

        // 1. Timing patterns
        for (var i = 0; i < size; i++)
        {
            SetFn(m, fn, 6, i, i % 2 == 0);
            SetFn(m, fn, i, 6, i % 2 == 0);
        }

        // 2. Three 7x7 finder patterns + 1-module white separator
        DrawFinder(m, fn, 3, 3, size);
        DrawFinder(m, fn, size - 4, 3, size);
        DrawFinder(m, fn, 3, size - 4, size);

        // 3. Alignment patterns (Version >= 2)
        var centers = spec.AlignCenters;
        for (var i = 0; i < centers.Length; i++)
        {
            for (var j = 0; j < centers.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == centers.Length - 1) || (i == centers.Length - 1 && j == 0))
                    continue;
                DrawAlignment(m, fn, centers[i], centers[j]);
            }
        }

        // 4. Reserve format info modules & dark module
        for (var i = 0; i <= 5; i++) SetFn(m, fn, 8, i, false);
        SetFn(m, fn, 8, 7, false);
        SetFn(m, fn, 8, 8, false);
        SetFn(m, fn, 7, 8, false);
        for (var i = 9; i < 15; i++) SetFn(m, fn, 14 - i, 8, false);

        for (var i = 0; i < 8; i++) SetFn(m, fn, size - 1 - i, 8, false);
        for (var i = 8; i < 15; i++) SetFn(m, fn, 8, size - 15 + i, false);
        SetFn(m, fn, 8, size - 8, true); // Dark module (4*V + 9, 8)
    }

    private static void DrawFinder(bool[,] m, bool[,] fn, int cx, int cy, int size)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var x = cx + dx;
                var y = cy + dy;
                if (x < 0 || x >= size || y < 0 || y >= size)
                    continue;
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFn(m, fn, x, y, dist != 2 && dist != 4);
            }
        }
    }

    private static void DrawAlignment(bool[,] m, bool[,] fn, int cx, int cy)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFn(m, fn, cx + dx, cy + dy, dist != 1);
            }
        }
    }

    private static void PlaceCodewords(bool[,] m, bool[,] fn, byte[] data, int size)
    {
        var bitIdx = 0;
        var totalBits = data.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;
            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (!fn[y, x] && bitIdx < totalBits)
                    {
                        m[y, x] = ((data[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] m, bool[,] fn, int mask, int size)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (fn[y, x])
                    continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                    7 => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
                    _ => false,
                };
                if (invert)
                    m[y, x] = !m[y, x];
            }
        }
    }

    private static void DrawFormatBits(bool[,] m, int mask, int size)
    {
        // EC Level M = format indicator 0b00
        var data = (0b00 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = ((data << 10) | rem) ^ 0x5412;

        // First copy around top-left finder
        for (var i = 0; i <= 5; i++) m[i, 8] = GetBit(bits, i);
        m[7, 8] = GetBit(bits, 6);
        m[8, 8] = GetBit(bits, 7);
        m[8, 7] = GetBit(bits, 8);
        for (var i = 9; i < 15; i++) m[8, 14 - i] = GetBit(bits, i);

        // Second copy split between top-right and bottom-left
        for (var i = 0; i < 8; i++) m[8, size - 1 - i] = GetBit(bits, i);
        for (var i = 8; i < 15; i++) m[size - 15 + i, 8] = GetBit(bits, i);
        m[size - 8, 8] = true; // Dark module
    }

    private static int ComputePenalty(bool[,] m, int size)
    {
        var penalty = 0;

        // Rule 1: adjacent modules in row/col with same color
        for (var y = 0; y < size; y++)
        {
            var runColor = m[y, 0];
            var runLen = 1;
            for (var x = 1; x < size; x++)
            {
                if (m[y, x] == runColor) { runLen++; }
                else
                {
                    if (runLen >= 5) penalty += 3 + (runLen - 5);
                    runColor = m[y, x];
                    runLen = 1;
                }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        for (var x = 0; x < size; x++)
        {
            var runColor = m[0, x];
            var runLen = 1;
            for (var y = 1; y < size; y++)
            {
                if (m[y, x] == runColor) { runLen++; }
                else
                {
                    if (runLen >= 5) penalty += 3 + (runLen - 5);
                    runColor = m[y, x];
                    runLen = 1;
                }
            }
            if (runLen >= 5) penalty += 3 + (runLen - 5);
        }

        // Rule 2: 2x2 blocks of same color
        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var c = m[y, x];
                if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1])
                    penalty += 3;
            }
        }

        // Rule 4: dark ratio balance
        var dark = 0;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                if (m[y, x]) dark++;
        var total = size * size;
        var k = Math.Abs(dark * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;
    }

    private static void SetFn(bool[,] m, bool[,] fn, int x, int y, bool dark)
    {
        m[y, x] = dark;
        fn[y, x] = true;
    }

    private static void AppendBits(List<bool> bits, int val, int count)
    {
        for (var i = count - 1; i >= 0; i--)
            bits.Add(((val >> i) & 1) != 0);
    }

    private static bool GetBit(int val, int bit) => ((val >> bit) & 1) != 0;
}
