using System.Text;
using DroidTrace.Core.Adb;

namespace DroidTrace.Tests;

[TestClass]
public sealed class QrCodeEncoderTests
{
    [TestMethod]
    public void BuildAdbPairingPayload_MatchesAndroidWirelessDebuggingSpec()
    {
        var payload = QrCodeEncoder.BuildAdbPairingPayload("ADB_WIFI_DroidTrace_1a2b3c", "847291");
        Assert.AreEqual("WIFI:T:ADB;S:ADB_WIFI_DroidTrace_1a2b3c;P:847291;;", payload);
    }

    [TestMethod]
    public void Encode_AdbPairingPayload_ProducesValidVersion4MatrixWithFinderTimingAndFormat()
    {
        var payload = QrCodeEncoder.BuildAdbPairingPayload("ADB_WIFI_DroidTrace_9f8e7d", "654321");
        var m = QrCodeEncoder.Encode(payload);

        // 50 bytes -> Version 4-M (33x33)
        Assert.AreEqual(33, m.GetLength(0));
        Assert.AreEqual(33, m.GetLength(1));

        AssertFinder(m, 0, 0);
        AssertFinder(m, 33 - 7, 0);
        AssertFinder(m, 0, 33 - 7);
        Assert.IsTrue(m[25, 8]); // Dark module (4*4+9, 8)

        for (var i = 8; i < 33 - 8; i++)
        {
            Assert.AreEqual(i % 2 == 0, m[6, i]);
            Assert.AreEqual(i % 2 == 0, m[i, 6]);
        }

        // 验证两处 Format Information 副本完全一致
        for (var i = 0; i <= 5; i++)
            Assert.AreEqual(m[i, 8], m[8, 33 - 1 - i]);
        Assert.AreEqual(m[7, 8], m[8, 33 - 1 - 6]);
        Assert.AreEqual(m[8, 8], m[8, 33 - 1 - 7]);
        Assert.AreEqual(m[8, 7], m[33 - 15 + 8, 8]);
    }

    [TestMethod]
    [DataRow("HELLO")]                                                          // Version 1-M (21x21)
    [DataRow("WIFI:T:ADB;S:DT_1;P:123456;;")]                                   // Version 2-M (25x25)
    [DataRow("WIFI:T:ADB;S:ADB_WIFI_DroidTrace_a1b2;P:998877;;")]               // Version 4-M (33x33)
    [DataRow("WIFI:T:ADB;S:ADB_WIFI_DroidTrace_1a2b3c;P:847291;;")]             // Version 4-M (33x33)
    [DataRow("WIFI:T:ADB;S:ADB_WIFI_DroidTrace_VeryLongServiceName_0123456789;P:654321;;")] // Version 5-M (37x37)
    [DataRow("WIFI:T:ADB;S:ADB_WIFI_DroidTrace_ExtraLongServiceName_0123456789_ABCDEFGHIJKL;P:112233;;")] // Version 6-M (41x41)
    public void Encode_RoundTripDecodeAndReedSolomonSyndrome_AreValid(string expected)
    {
        var matrix = QrCodeEncoder.Encode(expected);
        var decoded = DecodeByteModeLevelM(matrix);
        Assert.AreEqual(expected, decoded);
    }

    private static void AssertFinder(bool[,] m, int left, int top)
    {
        for (var dy = 0; dy < 7; dy++)
        {
            for (var dx = 0; dx < 7; dx++)
            {
                var border = dx == 0 || dx == 6 || dy == 0 || dy == 6;
                var inner = dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4;
                Assert.AreEqual(border || inner, m[top + dy, left + dx], $"Finder mismatch at ({left + dx},{top + dy})");
            }
        }
    }

    /// <summary>独立 ISO/IEC 18004 解码与 Reed-Solomon 校验子验证器（EC Level M, V1~V6）。</summary>
    private static string DecodeByteModeLevelM(bool[,] m)
    {
        var size = m.GetLength(0);
        Assert.AreEqual(size, m.GetLength(1));
        var version = (size - 17) / 4;
        Assert.IsTrue(version is >= 1 and <= 6, $"Unexpected QR version {version}");

        // 1. 读取并校对两份 15-bit Format Information
        var fmtA = 0;
        for (var i = 0; i <= 5; i++) if (m[i, 8]) fmtA |= 1 << i;
        if (m[7, 8]) fmtA |= 1 << 6;
        if (m[8, 8]) fmtA |= 1 << 7;
        if (m[8, 7]) fmtA |= 1 << 8;
        for (var i = 9; i < 15; i++) if (m[8, 14 - i]) fmtA |= 1 << i;

        var fmtB = 0;
        for (var i = 0; i < 8; i++) if (m[8, size - 1 - i]) fmtB |= 1 << i;
        for (var i = 8; i < 15; i++) if (m[size - 15 + i, 8]) fmtB |= 1 << i;

        Assert.AreEqual(fmtA, fmtB, "Two format info copies must be identical.");

        var unmaskedFmt = fmtA ^ 0x5412;
        // 校验 BCH(15,5) 余数为 0
        var bchRem = unmaskedFmt;
        for (var shift = 4; shift >= 0; shift--)
        {
            if (((bchRem >> (shift + 10)) & 1) != 0)
                bchRem ^= 0x537 << shift;
        }
        Assert.AreEqual(0, bchRem, "Format BCH(15,5) remainder must be 0.");

        var ecIndicator = (unmaskedFmt >> 13) & 0b11;
        var mask = (unmaskedFmt >> 10) & 0b111;
        Assert.AreEqual(0b00, ecIndicator, "Expected EC Level M (0b00).");

        // 2. 标记功能区并去掩码读取码字流
        var (totalData, ecPerBlock, blocks, alignCenters) = version switch
        {
            1 => (16, 10, 1, Array.Empty<int>()),
            2 => (28, 16, 1, new[] { 6, 18 }),
            3 => (44, 26, 1, new[] { 6, 22 }),
            4 => (64, 18, 2, new[] { 6, 26 }),
            5 => (86, 24, 2, new[] { 6, 30 }),
            6 => (108, 16, 4, new[] { 6, 34 }),
            _ => throw new InvalidOperationException(),
        };

        var fn = BuildFunctionMask(size, alignCenters);
        var totalCodewords = totalData + blocks * ecPerBlock;
        var codewords = new byte[totalCodewords];
        var bitIdx = 0;
        var totalBits = totalCodewords * 8;

        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (fn[y, x] || bitIdx >= totalBits)
                        continue;

                    var bit = m[y, x] ^ MaskBit(mask, x, y);
                    if (bit)
                        codewords[bitIdx >> 3] |= (byte)(1 << (7 - (bitIdx & 7)));
                    bitIdx++;
                }
            }
        }
        Assert.AreEqual(totalBits, bitIdx);

        // 3. 解交织并验证每个块的 Reed-Solomon 校验子全为 0
        var dataPerBlock = totalData / blocks;
        var fullData = new byte[totalData];
        for (var b = 0; b < blocks; b++)
        {
            var block = new byte[dataPerBlock + ecPerBlock];
            for (var i = 0; i < dataPerBlock; i++)
            {
                var val = codewords[i * blocks + b];
                block[i] = val;
                fullData[b * dataPerBlock + i] = val;
            }
            for (var i = 0; i < ecPerBlock; i++)
                block[dataPerBlock + i] = codewords[totalData + i * blocks + b];

            // 在 GF(256) (0x11D) 上对根 alpha^0 .. alpha^(ecPerBlock-1) 求值必须全为 0
            byte root = 1;
            for (var k = 0; k < ecPerBlock; k++)
            {
                byte syndrome = 0;
                foreach (var coeff in block)
                    syndrome = (byte)(GfMul(syndrome, root) ^ coeff);
                Assert.AreEqual(0, syndrome, $"RS syndrome S_{k} non-zero in block {b}.");
                root = GfMul(root, 0x02);
            }
        }

        // 4. 解析 Byte Mode 比特流
        var mode = ReadBits(fullData, 0, 4);
        Assert.AreEqual(0b0100, mode, "Expected Byte Mode (0100).");
        var len = ReadBits(fullData, 4, 8);
        var bytes = new byte[len];
        for (var i = 0; i < len; i++)
            bytes[i] = (byte)ReadBits(fullData, 12 + i * 8, 8);
        return Encoding.UTF8.GetString(bytes);
    }

    private static bool[,] BuildFunctionMask(int size, int[] alignCenters)
    {
        var fn = new bool[size, size];
        for (var i = 0; i < size; i++) { fn[6, i] = true; fn[i, 6] = true; }
        MarkRect(fn, 0, 0, 9, 9, size);
        MarkRect(fn, size - 8, 0, 8, 9, size);
        MarkRect(fn, 0, size - 8, 9, 8, size);
        foreach (var cy in alignCenters)
        {
            foreach (var cx in alignCenters)
            {
                if ((cx == 6 && cy == 6) || (cx == 6 && cy == size - 7) || (cx == size - 7 && cy == 6))
                    continue;
                MarkRect(fn, cx - 2, cy - 2, 5, 5, size);
            }
        }
        return fn;
    }

    private static void MarkRect(bool[,] fn, int left, int top, int w, int h, int size)
    {
        for (var y = top; y < top + h; y++)
            for (var x = left; x < left + w; x++)
                if (x >= 0 && x < size && y >= 0 && y < size)
                    fn[y, x] = true;
    }

    private static bool MaskBit(int mask, int x, int y) => mask switch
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

    private static int ReadBits(byte[] data, int bitOffset, int count)
    {
        var val = 0;
        for (var i = 0; i < count; i++)
        {
            var idx = bitOffset + i;
            var bit = (data[idx >> 3] >> (7 - (idx & 7))) & 1;
            val = (val << 1) | bit;
        }
        return val;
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
}
