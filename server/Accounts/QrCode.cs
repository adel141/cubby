using System.Text;

namespace Cubby.Accounts;

/// <summary>
/// A QR code (model 2, byte mode, error correction level M) for the authenticator app, drawn as an SVG image address.
/// Written here so the shop needs no package for it. It holds up to 2,331 bytes, far more than an otpauth address.
/// </summary>
public sealed class QrCode
{
    // Error correction level M: codewords per block, and number of blocks, for versions 1 to 40.
    private static readonly int[] EccPerBlock =
    [
        10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26,
        26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28,
    ];

    private static readonly int[] Blocks =
    [
        1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16,
        17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49,
    ];
    private const int FormatBitsM = 0;

    public int Size { get; }
    private readonly bool[,] dark;
    private readonly bool[,] reserved;

    private QrCode(int version)
    {
        Size = version * 4 + 17;
        dark = new bool[Size, Size];
        reserved = new bool[Size, Size];
    }

    public bool IsDark(int x, int y) => dark[y, x];

    public static QrCode Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        for (var version = 1; version <= 40; version++)
        {
            var capacity = DataCodewords(version) * 8;
            var countBits = version <= 9 ? 8 : 16;
            if (4 + countBits + data.Length * 8 > capacity) continue;

            var bits = new List<bool>();
            void Put(int value, int length)
            {
                for (var i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
            }
            Put(0b0100, 4);
            Put(data.Length, countBits);
            foreach (var b in data) Put(b, 8);
            Put(0, Math.Min(4, capacity - bits.Count));
            Put(0, (8 - bits.Count % 8) % 8);
            var codewords = new List<byte>();
            for (var i = 0; i < bits.Count; i += 8)
            {
                var value = 0;
                for (var j = 0; j < 8; j++) value = (value << 1) | (bits[i + j] ? 1 : 0);
                codewords.Add((byte)value);
            }
            for (var pad = 0xEC; codewords.Count < capacity / 8; pad ^= 0xEC ^ 0x11) codewords.Add((byte)pad);

            var code = new QrCode(version);
            code.DrawFunctionPatterns(version);
            code.DrawCodewords(AddErrorCorrection(version, [.. codewords]));
            code.ApplyBestMask();
            return code;
        }
        throw new ArgumentException("Too long for a QR code", nameof(text));
    }

    /// <summary>An SVG image address, black on white with the usual quiet border.</summary>
    public string ToSvgDataUrl()
    {
        var path = new StringBuilder();
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
                if (dark[y, x]) path.Append($"M{x + 4},{y + 4}h1v1h-1z");
        var svg = $"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {Size + 8} {Size + 8}" shape-rendering="crispEdges"><rect width="{Size + 8}" height="{Size + 8}" fill="#fff"/><path d="{path}" fill="#000"/></svg>""";
        return "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
    }

    private static int RawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var align = version / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (version >= 7) result -= 36;
        }
        return result;
    }

    private static int DataCodewords(int version) =>
        RawDataModules(version) / 8 - EccPerBlock[version - 1] * Blocks[version - 1];

    private static byte[] AddErrorCorrection(int version, byte[] data)
    {
        var blockCount = Blocks[version - 1];
        var eccLength = EccPerBlock[version - 1];
        var rawCodewords = RawDataModules(version) / 8;
        var shortBlocks = blockCount - rawCodewords % blockCount;
        var shortLength = rawCodewords / blockCount;
        var divisor = Divisor(eccLength);

        var blocks = new List<byte[]>();
        for (int i = 0, k = 0; i < blockCount; i++)
        {
            var length = shortLength - eccLength + (i < shortBlocks ? 0 : 1);
            var part = data[k..(k + length)];
            k += length;
            var ecc = Remainder(part, divisor);
            var block = new List<byte>(part);
            if (i < shortBlocks) block.Add(0);
            block.AddRange(ecc);
            blocks.Add([.. block]);
        }

        var result = new List<byte>();
        for (var i = 0; i < blocks[0].Length; i++)
            for (var j = 0; j < blocks.Count; j++)
                if (i != shortLength - eccLength || j >= shortBlocks) result.Add(blocks[j][i]);
        return [.. result];
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Multiply(root, 0x02);
        }
        return result;
    }

    private static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
        }
        return result;
    }

    private static byte Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private void Set(int x, int y, bool isDark)
    {
        dark[y, x] = isDark;
        reserved[y, x] = true;
    }

    private void DrawFunctionPatterns(int version)
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);

        var positions = AlignmentPositions(version);
        for (var i = 0; i < positions.Length; i++)
            for (var j = 0; j < positions.Length; j++)
                if (!(i == 0 && j == 0 || i == 0 && j == positions.Length - 1 || i == positions.Length - 1 && j == 0))
                    DrawAlignment(positions[i], positions[j]);

        DrawFormatBits(0);
        if (version >= 7)
        {
            var remainder = version;
            for (var i = 0; i < 12; i++) remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
            var bits = (version << 12) | remainder;
            for (var i = 0; i < 18; i++)
            {
                var bit = ((bits >> i) & 1) != 0;
                int a = Size - 11 + i % 3, b = i / 3;
                Set(a, b, bit);
                Set(b, a, bit);
            }
        }
    }

    private int[] AlignmentPositions(int version)
    {
        if (version == 1) return [];
        var count = version / 7 + 2;
        var step = (version * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, position = Size - 7; i >= 1; i--, position -= step) result[i] = position;
        return result;
    }

    private void DrawFinder(int cx, int cy)
    {
        for (var dy = -4; dy <= 4; dy++)
            for (var dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if (x < 0 || x >= Size || y < 0 || y >= Size) continue;
                var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                Set(x, y, distance != 2 && distance != 4);
            }
    }

    private void DrawAlignment(int cx, int cy)
    {
        for (var dy = -2; dy <= 2; dy++)
            for (var dx = -2; dx <= 2; dx++)
                Set(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    private void DrawFormatBits(int mask)
    {
        var data = (FormatBitsM << 3) | mask;
        var remainder = data;
        for (var i = 0; i < 10; i++) remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        var bits = ((data << 10) | remainder) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        for (var i = 0; i <= 5; i++) Set(8, i, Bit(i));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (var i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));

        for (var i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(i));
        for (var i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(i));
        Set(8, Size - 8, true);
    }

    private void DrawCodewords(byte[] codewords)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vertical = 0; vertical < Size; vertical++)
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - vertical : vertical;
                    if (reserved[y, x] || i >= codewords.Length * 8) continue;
                    dark[y, x] = ((codewords[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                    i++;
                }
        }
    }

    private static bool Masked(int mask, int x, int y) => mask switch
    {
        0 => (x + y) % 2 == 0,
        1 => y % 2 == 0,
        2 => x % 3 == 0,
        3 => (x + y) % 3 == 0,
        4 => (x / 3 + y / 2) % 2 == 0,
        5 => x * y % 2 + x * y % 3 == 0,
        6 => (x * y % 2 + x * y % 3) % 2 == 0,
        _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
    };

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
                if (!reserved[y, x] && Masked(mask, x, y)) dark[y, x] = !dark[y, x];
    }

    private void ApplyBestMask()
    {
        var best = 0;
        var lowest = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask);
            DrawFormatBits(mask);
            var penalty = Penalty();
            if (penalty < lowest)
            {
                lowest = penalty;
                best = mask;
            }
            ApplyMask(mask);
        }
        ApplyMask(best);
        DrawFormatBits(best);
    }

    /// <summary>The four penalty rules of the QR standard: long runs, 2x2 blocks, finder-like patterns, and balance.</summary>
    private int Penalty()
    {
        var score = 0;
        for (var pass = 0; pass < 2; pass++)
            for (var a = 0; a < Size; a++)
            {
                var run = 1;
                var line = new bool[Size];
                for (var b = 0; b < Size; b++) line[b] = pass == 0 ? dark[a, b] : dark[b, a];
                for (var b = 1; b < Size; b++)
                {
                    if (line[b] == line[b - 1])
                    {
                        run++;
                        if (run == 5) score += 3;
                        else if (run > 5) score++;
                    }
                    else run = 1;
                }
                for (var b = 0; b + 10 < Size; b++)
                {
                    var finder = line[b + 4] && !line[b + 5] && line[b + 6] && line[b + 7] && line[b + 8] && !line[b + 9] && line[b + 10];
                    var before = !line[b] && !line[b + 1] && !line[b + 2] && !line[b + 3];
                    var finderFirst = line[b] && !line[b + 1] && line[b + 2] && line[b + 3] && line[b + 4] && !line[b + 5] && line[b + 6];
                    var after = !line[b + 7] && !line[b + 8] && !line[b + 9] && !line[b + 10];
                    if (finder && before) score += 40;
                    if (finderFirst && after) score += 40;
                }
            }
        var darkCount = 0;
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                if (dark[y, x]) darkCount++;
                if (x + 1 < Size && y + 1 < Size && dark[y, x] == dark[y, x + 1] && dark[y, x] == dark[y + 1, x] && dark[y, x] == dark[y + 1, x + 1])
                    score += 3;
            }
        var total = Size * Size;
        score += ((Math.Abs(darkCount * 20 - total * 10) + total - 1) / total - 1) * 10;
        return score;
    }
}
