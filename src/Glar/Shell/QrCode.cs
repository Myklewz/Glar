using System.Text;

namespace Glar;

/// <summary>
/// A small QR code encoder: bytes only, error correction level M, versions 1 to 10
/// (up to 213 bytes), which is plenty for a link. Follows ISO/IEC 18004.
/// </summary>
internal sealed class QrCode
{
    // Per version, at level M: all codewords, error correction codewords per block, blocks.
    private static readonly (int Total, int Ecc, int Blocks)[] Specs =
    [
        (26, 10, 1), (44, 16, 1), (70, 26, 1), (100, 18, 2), (134, 24, 2),
        (172, 16, 4), (196, 18, 4), (242, 22, 4), (292, 22, 5), (346, 26, 5),
    ];

    private static readonly int[][] Alignment =
    [
        [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50],
    ];

    private readonly bool[,] _dark;
    private readonly bool[,] _fixed; // finder, timing, alignment, format: not data, never masked

    public int Version { get; }
    /// <summary>Modules along one side, without the quiet zone.</summary>
    public int Size { get; }
    /// <summary>Whether the module is dark.</summary>
    public bool this[int x, int y] => _dark[x, y];

    /// <summary>Encodes the text (as UTF-8) in the smallest version it fits.</summary>
    public static QrCode Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        for (int v = 1; v <= Specs.Length; v++)
        {
            if (4 + LengthBits(v) + 8 * data.Length <= 8 * DataCodewords(v)) return new QrCode(v, data);
        }
        throw new ArgumentException("Too long for a QR code", nameof(text));
    }

    private static int LengthBits(int version) => version < 10 ? 8 : 16;

    private static int DataCodewords(int version)
    {
        var (total, ecc, blocks) = Specs[version - 1];
        return total - ecc * blocks;
    }

    private QrCode(int version, byte[] data)
    {
        Version = version;
        Size = 17 + 4 * version;
        _dark = new bool[Size, Size];
        _fixed = new bool[Size, Size];
        DrawPatterns();
        PlaceData(AddErrorCorrection(Pack(data)));

        int best = 0, bestPenalty = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask);
            DrawFormat(mask);
            int penalty = Penalty();
            if (penalty < bestPenalty) (best, bestPenalty) = (mask, penalty);
            ApplyMask(mask); // the same flip again takes it off
        }
        ApplyMask(best);
        DrawFormat(best);
    }

    // ------------------------------------------------------------------ codewords

    /// <summary>Mode, length, the bytes, and padding up to the version's capacity.</summary>
    private byte[] Pack(byte[] data)
    {
        var result = new byte[DataCodewords(Version)];
        int at = 0;
        void Put(int value, int bits)
        {
            for (int i = bits - 1; i >= 0; i--, at++)
                if ((value >> i & 1) != 0) result[at >> 3] |= (byte)(0x80 >> (at & 7));
        }
        Put(0b0100, 4); // byte mode
        Put(data.Length, LengthBits(Version));
        foreach (byte b in data) Put(b, 8);
        at = Math.Min(at + 4, result.Length * 8); // terminator
        int next = (at + 7) / 8;
        for (byte pad = 0xEC; next < result.Length; next++, pad ^= 0xEC ^ 0x11) result[next] = pad;
        return result;
    }

    /// <summary>Splits the data into blocks, gives each its check bytes, and interleaves them.</summary>
    private byte[] AddErrorCorrection(byte[] data)
    {
        var (total, ecc, blocks) = Specs[Version - 1];
        int shortLength = data.Length / blocks, longBlocks = data.Length % blocks;
        var generator = Generator(ecc);
        var parts = new List<(byte[] Data, byte[] Ecc)>();
        for (int i = 0, at = 0; i < blocks; i++)
        {
            // The blocks with one byte more come last.
            int length = shortLength + (i >= blocks - longBlocks ? 1 : 0);
            var part = data.AsSpan(at, length).ToArray();
            parts.Add((part, Remainder(part, generator)));
            at += length;
        }
        var result = new List<byte>(total);
        for (int i = 0; i <= shortLength; i++)
            foreach (var p in parts)
                if (i < p.Data.Length) result.Add(p.Data[i]);
        for (int i = 0; i < ecc; i++)
            foreach (var p in parts) result.Add(p.Ecc[i]);
        return result.ToArray();
    }

    /// <summary>The Reed-Solomon generator polynomial, highest power first, without the leading 1.</summary>
    private static byte[] Generator(int degree)
    {
        var g = new byte[degree];
        g[^1] = 1;
        byte root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                g[j] = Multiply(g[j], root);
                if (j + 1 < degree) g[j] ^= g[j + 1];
            }
            root = Multiply(root, 2);
        }
        return g;
    }

    private static byte[] Remainder(byte[] data, byte[] generator)
    {
        var r = new byte[generator.Length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ r[0]);
            Array.Copy(r, 1, r, 0, r.Length - 1);
            r[^1] = 0;
            for (int i = 0; i < r.Length; i++) r[i] ^= Multiply(generator[i], factor);
        }
        return r;
    }

    /// <summary>Multiplies in GF(256) with the QR polynomial 0x11D.</summary>
    private static byte Multiply(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = z << 1 ^ (z >> 7) * 0x11D;
            z ^= (y >> i & 1) * x;
        }
        return (byte)z;
    }

    // ------------------------------------------------------------------ the matrix

    private void Fix(int x, int y, bool dark)
    {
        _dark[x, y] = dark;
        _fixed[x, y] = true;
    }

    private void DrawPatterns()
    {
        for (int i = 0; i < Size; i++)
        {
            Fix(6, i, i % 2 == 0);
            Fix(i, 6, i % 2 == 0);
        }
        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);

        var centers = Alignment[Version - 1];
        foreach (int cx in centers)
        foreach (int cy in centers)
        {
            // The three corners with a finder have no alignment pattern.
            if (cx == 6 && cy == 6 || cx == 6 && cy == centers[^1] || cx == centers[^1] && cy == 6) continue;
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                Fix(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        DrawFormat(0); // reserves its place; the real one comes with the mask
        if (Version >= 7) DrawVersion();
    }

    private void DrawFinder(int cx, int cy)
    {
        for (int dy = -4; dy <= 4; dy++)
        for (int dx = -4; dx <= 4; dx++)
        {
            int x = cx + dx, y = cy + dy;
            if (x < 0 || y < 0 || x >= Size || y >= Size) continue;
            int ring = Math.Max(Math.Abs(dx), Math.Abs(dy));
            Fix(x, y, ring != 2 && ring != 4);
        }
    }

    /// <summary>The level and mask, with their own check bits, twice.</summary>
    private void DrawFormat(int mask)
    {
        int data = mask; // level M is 00
        int rem = data;
        for (int i = 0; i < 10; i++) rem = rem << 1 ^ (rem >> 9) * 0x537;
        int bits = (data << 10 | rem) ^ 0x5412;
        bool Bit(int i) => (bits >> i & 1) != 0;

        for (int i = 0; i <= 5; i++) Fix(8, i, Bit(i));
        Fix(8, 7, Bit(6));
        Fix(8, 8, Bit(7));
        Fix(7, 8, Bit(8));
        for (int i = 9; i < 15; i++) Fix(14 - i, 8, Bit(i));

        for (int i = 0; i < 8; i++) Fix(Size - 1 - i, 8, Bit(i));
        for (int i = 8; i < 15; i++) Fix(8, Size - 15 + i, Bit(i));
        Fix(8, Size - 8, true);
    }

    private void DrawVersion()
    {
        int rem = Version;
        for (int i = 0; i < 12; i++) rem = rem << 1 ^ (rem >> 11) * 0x1F25;
        int bits = Version << 12 | rem;
        for (int i = 0; i < 18; i++)
        {
            bool dark = (bits >> i & 1) != 0;
            int a = Size - 11 + i % 3, b = i / 3;
            Fix(a, b, dark);
            Fix(b, a, dark);
        }
    }

    /// <summary>Fills the free modules in the zigzag of column pairs, from the bottom right.</summary>
    private void PlaceData(byte[] codewords)
    {
        int bit = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5; // the timing column is skipped
            bool upward = (right + 1 & 2) == 0;
            for (int step = 0; step < Size; step++)
            {
                int y = upward ? Size - 1 - step : step;
                for (int x = right; x > right - 2; x--)
                {
                    if (_fixed[x, y] || bit >= codewords.Length * 8) continue;
                    _dark[x, y] = (codewords[bit >> 3] >> 7 - (bit & 7) & 1) != 0;
                    bit++;
                }
            }
        }
    }

    private void ApplyMask(int mask)
    {
        for (int y = 0; y < Size; y++)
        for (int x = 0; x < Size; x++)
        {
            bool flip = mask switch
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
            if (flip && !_fixed[x, y]) _dark[x, y] ^= true;
        }
    }

    /// <summary>How hard the pattern is on a scanner: long runs, blocks, finder look-alikes, imbalance.</summary>
    private int Penalty()
    {
        int score = 0, dark = 0;
        for (int swap = 0; swap < 2; swap++)
        for (int a = 0; a < Size; a++)
        {
            int run = 0, window = 0;
            bool last = false;
            for (int b = 0; b < Size; b++)
            {
                bool d = swap == 0 ? _dark[b, a] : _dark[a, b];
                run = b > 0 && d == last ? run + 1 : 1;
                last = d;
                if (run == 5) score += 3;
                else if (run > 5) score++;
                // 1:1:3:1:1 with four light modules on one side
                window = (window << 1 | (d ? 1 : 0)) & 0x7FF;
                if (b >= 10 && window is 0b10111010000 or 0b00001011101) score += 40;
                if (swap == 0 && d) dark++;
            }
        }
        for (int y = 0; y < Size - 1; y++)
        for (int x = 0; x < Size - 1; x++)
        {
            bool d = _dark[x, y];
            if (d == _dark[x + 1, y] && d == _dark[x, y + 1] && d == _dark[x + 1, y + 1]) score += 3;
        }
        int cells = Size * Size;
        score += Math.Abs(dark * 20 - cells * 10) / cells * 10;
        return score;
    }
}
