using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

namespace DeskLink.Core;

public sealed class QrMatrix
{
    private readonly bool[,] _modules;

    public int Version { get; }
    public int Size { get; }

    internal QrMatrix(int version, bool[,] modules)
    {
        Version = version;
        Size = modules.GetLength(0);
        _modules = modules;
    }

    public bool GetModule(int x, int y) =>
        x >= 0 && y >= 0 && x < Size && y < Size && _modules[y, x];
}

/// <summary>
/// Pure ISO/IEC 18004 QR Code generator (Byte mode, Error Correction Level M, Versions 1..10).
/// </summary>
public static class QrCodeGenerator
{
    // Format bits for EC Level M = 00.
    private const int EcFormatBitsM = 0;

    private sealed record VersionSpec(
        int Version,
        int TotalCodewords,
        int EcCodewordsPerBlock,
        int NumBlocks,
        int[] AlignmentCenters);

    // Exact ISO/IEC 18004 tables for EC Level M, Versions 1..10.
    private static readonly VersionSpec[] Versions =
    [
        new(1,   26, 10, 1, []),
        new(2,   44, 16, 1, [6, 18]),
        new(3,   70, 26, 1, [6, 22]),
        new(4,  100, 18, 2, [6, 26]),
        new(5,  134, 24, 2, [6, 30]),
        new(6,  172, 16, 4, [6, 34]),
        new(7,  196, 18, 4, [6, 22, 38]),
        new(8,  242, 22, 4, [6, 24, 42]),
        new(9,  292, 22, 5, [6, 26, 46]),
        new(10, 346, 26, 5, [6, 28, 50])
    ];

    public static QrMatrix Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] payload = Encoding.UTF8.GetBytes(text);

        var spec = SelectVersion(payload.Length);
        int dataCodewordsCount = spec.TotalCodewords - spec.EcCodewordsPerBlock * spec.NumBlocks;

        byte[] dataCodewords = BuildDataCodewords(payload, spec.Version, dataCodewordsCount);
        byte[] allCodewords = AddEccAndInterleave(dataCodewords, spec);

        int size = 17 + 4 * spec.Version;
        bool[,] baseModules = new bool[size, size];
        bool[,] isFunction = new bool[size, size];

        DrawFunctionPatterns(baseModules, isFunction, spec);
        DrawCodewords(baseModules, isFunction, allCodewords);

        int bestMask = 0;
        int minPenalty = int.MaxValue;
        bool[,]? bestModules = null;

        for (int mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseModules.Clone();
            ApplyMask(candidate, isFunction, mask);
            DrawFormatBits(candidate, mask);
            if (spec.Version >= 7)
                DrawVersionBits(candidate, spec.Version);

            int penalty = ComputePenaltyScore(candidate);
            if (penalty < minPenalty)
            {
                minPenalty = penalty;
                bestMask = mask;
                bestModules = candidate;
            }
        }

        _ = bestMask;
        return new QrMatrix(spec.Version, bestModules!);
    }

    public static Bitmap RenderBitmap(string text, int pixelsPerModule = 6, int quietZone = 4)
    {
        if (pixelsPerModule < 1)
            pixelsPerModule = 1;
        if (quietZone < 0)
            quietZone = 0;

        var matrix = Encode(text);
        int imgSize = (matrix.Size + quietZone * 2) * pixelsPerModule;
        var bitmap = new Bitmap(imgSize, imgSize, PixelFormat.Format32bppArgb);

        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        using var dark = new SolidBrush(Color.Black);

        for (int y = 0; y < matrix.Size; y++)
        {
            for (int x = 0; x < matrix.Size; x++)
            {
                if (matrix.GetModule(x, y))
                {
                    g.FillRectangle(
                        dark,
                        (x + quietZone) * pixelsPerModule,
                        (y + quietZone) * pixelsPerModule,
                        pixelsPerModule,
                        pixelsPerModule);
                }
            }
        }

        return bitmap;
    }

    private static VersionSpec SelectVersion(int byteLength)
    {
        foreach (var spec in Versions)
        {
            int dataBytes = spec.TotalCodewords - spec.EcCodewordsPerBlock * spec.NumBlocks;
            int countBits = spec.Version <= 9 ? 8 : 16;
            int usedBits = 4 + countBits + byteLength * 8;
            if (usedBits <= dataBytes * 8)
                return spec;
        }

        throw new ArgumentException(
            $"Текст слишком длинный для QR-кода (байт: {byteLength}, макс: 213).",
            nameof(byteLength));
    }

    private static byte[] BuildDataCodewords(byte[] payload, int version, int dataCapacityBytes)
    {
        var bits = new List<bool>(dataCapacityBytes * 8);

        void AppendBits(int value, int length)
        {
            for (int i = length - 1; i >= 0; i--)
                bits.Add(((value >> i) & 1) != 0);
        }

        // Mode indicator: Byte (0100).
        AppendBits(0b0100, 4);

        // Character count indicator.
        int countBits = version <= 9 ? 8 : 16;
        AppendBits(payload.Length, countBits);

        foreach (byte b in payload)
            AppendBits(b, 8);

        int capacityBits = dataCapacityBytes * 8;
        int terminatorLen = Math.Min(4, capacityBits - bits.Count);
        AppendBits(0, terminatorLen);

        int alignLen = (8 - (bits.Count % 8)) % 8;
        AppendBits(0, alignLen);

        byte[] result = new byte[dataCapacityBytes];
        int byteIndex = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            int val = 0;
            for (int j = 0; j < 8; j++)
                val = (val << 1) | (bits[i + j] ? 1 : 0);
            result[byteIndex++] = (byte)val;
        }

        // Pad bytes: 0xEC, 0x11 alternating.
        byte pad = 0xEC;
        while (byteIndex < result.Length)
        {
            result[byteIndex++] = pad;
            pad = pad == 0xEC ? (byte)0x11 : (byte)0xEC;
        }

        return result;
    }

    private static byte[] AddEccAndInterleave(byte[] data, VersionSpec spec)
    {
        int numBlocks = spec.NumBlocks;
        int blockEccLen = spec.EcCodewordsPerBlock;
        int totalDataLen = data.Length;
        int shortBlockDataLen = totalDataLen / numBlocks;
        int numShortBlocks = numBlocks - (totalDataLen % numBlocks);

        byte[] divisor = ReedSolomonComputeDivisor(blockEccLen);
        var dataBlocks = new byte[numBlocks][];
        var eccBlocks = new byte[numBlocks][];

        int offset = 0;
        for (int i = 0; i < numBlocks; i++)
        {
            int len = shortBlockDataLen + (i < numShortBlocks ? 0 : 1);
            byte[] block = new byte[len];
            Array.Copy(data, offset, block, 0, len);
            offset += len;

            dataBlocks[i] = block;
            eccBlocks[i] = ReedSolomonComputeRemainder(block, divisor);
        }

        byte[] output = new byte[spec.TotalCodewords];
        int pos = 0;
        int maxDataLen = shortBlockDataLen + (numShortBlocks == numBlocks ? 0 : 1);

        for (int i = 0; i < maxDataLen; i++)
        {
            for (int b = 0; b < numBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                    output[pos++] = dataBlocks[b][i];
            }
        }

        for (int i = 0; i < blockEccLen; i++)
        {
            for (int b = 0; b < numBlocks; b++)
                output[pos++] = eccBlocks[b][i];
        }

        return output;
    }

    private static byte[] ReedSolomonComputeDivisor(int degree)
    {
        byte[] result = new byte[degree];
        result[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = (byte)GfMultiply(result[j], root);
                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }
            root = GfMultiply(root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonComputeRemainder(byte[] data, byte[] divisor)
    {
        byte[] result = new byte[divisor.Length];
        foreach (byte b in data)
        {
            int factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (int i = 0; i < divisor.Length; i++)
                result[i] ^= (byte)GfMultiply(divisor[i], factor);
        }
        return result;
    }

    // GF(2^8) multiplication modulo x^8 + x^4 + x^3 + x^2 + 1 (0x11D).
    private static int GfMultiply(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return z;
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec spec)
    {
        int size = modules.GetLength(0);

        void SetFn(int x, int y, bool dark)
        {
            if (x < 0 || y < 0 || x >= size || y >= size)
                return;
            modules[y, x] = dark;
            isFunction[y, x] = true;
        }

        // Timing patterns.
        for (int i = 0; i < size; i++)
        {
            SetFn(6, i, i % 2 == 0);
            SetFn(i, 6, i % 2 == 0);
        }

        // 3 finder patterns + separators.
        void DrawFinder(int centerX, int centerY)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    bool dark = dist is not (2 or 4);
                    SetFn(centerX + dx, centerY + dy, dark);
                }
            }
        }

        DrawFinder(3, 3);
        DrawFinder(size - 4, 3);
        DrawFinder(3, size - 4);

        // Alignment patterns.
        int[] centers = spec.AlignmentCenters;
        for (int i = 0; i < centers.Length; i++)
        {
            for (int j = 0; j < centers.Length; j++)
            {
                bool overlapsFinder = (i == 0 && j == 0)
                    || (i == 0 && j == centers.Length - 1)
                    || (i == centers.Length - 1 && j == 0);
                if (overlapsFinder)
                    continue;

                int cx = centers[i];
                int cy = centers[j];
                for (int dy = -2; dy <= 2; dy++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        bool dark = Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1;
                        SetFn(cx + dx, cy + dy, dark);
                    }
                }
            }
        }

        // Reserve format info zones (and dark module).
        for (int i = 0; i <= 5; i++)
            SetFn(8, i, false);
        SetFn(8, 7, false);
        SetFn(8, 8, false);
        SetFn(7, 8, false);
        for (int i = 9; i < 15; i++)
            SetFn(14 - i, 8, false);
        for (int i = 0; i < 8; i++)
            SetFn(size - 1 - i, 8, false);
        for (int i = 8; i < 15; i++)
            SetFn(8, size - 15 + i, false);
        SetFn(8, size - 8, true); // Dark module.

        // Reserve version info zones for Version >= 7.
        if (spec.Version >= 7)
        {
            for (int i = 0; i < 18; i++)
            {
                int a = size - 11 + (i % 3);
                int b = i / 3;
                SetFn(a, b, false);
                SetFn(b, a, false);
            }
        }
    }

    private static void DrawCodewords(bool[,] modules, bool[,] isFunction, byte[] data)
    {
        int size = modules.GetLength(0);
        int bitIndex = 0;
        int totalBits = data.Length * 8;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;

            for (int vert = 0; vert < size; vert++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;

                    if (!isFunction[y, x] && bitIndex < totalBits)
                    {
                        bool bit = ((data[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        modules[y, x] = bit;
                        bitIndex++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask)
    {
        int size = modules.GetLength(0);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (isFunction[y, x])
                    continue;

                bool invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                    7 => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
                    _ => false
                };

                if (invert)
                    modules[y, x] = !modules[y, x];
            }
        }
    }

    private static void DrawFormatBits(bool[,] modules, int mask)
    {
        int size = modules.GetLength(0);
        int data = (EcFormatBitsM << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;

        static bool Bit(int value, int i) => ((value >> i) & 1) != 0;

        // First copy.
        for (int i = 0; i <= 5; i++)
            modules[i, 8] = Bit(bits, i);
        modules[7, 8] = Bit(bits, 6);
        modules[8, 8] = Bit(bits, 7);
        modules[8, 7] = Bit(bits, 8);
        for (int i = 9; i < 15; i++)
            modules[8, 14 - i] = Bit(bits, i);

        // Second copy.
        for (int i = 0; i < 8; i++)
            modules[8, size - 1 - i] = Bit(bits, i);
        for (int i = 8; i < 15; i++)
            modules[size - 15 + i, 8] = Bit(bits, i);
        modules[size - 8, 8] = true; // Dark module.
    }

    private static void DrawVersionBits(bool[,] modules, int version)
    {
        int size = modules.GetLength(0);
        int rem = version;
        for (int i = 0; i < 12; i++)
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        int bits = (version << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool dark = ((bits >> i) & 1) != 0;
            int a = size - 11 + (i % 3);
            int b = i / 3;
            modules[b, a] = dark;
            modules[a, b] = dark;
        }
    }

    private static int ComputePenaltyScore(bool[,] modules)
    {
        int size = modules.GetLength(0);
        int result = 0;

        // Rule 1: runs in rows.
        for (int y = 0; y < size; y++)
        {
            bool color = modules[y, 0];
            int run = 1;
            for (int x = 1; x < size; x++)
            {
                if (modules[y, x] == color)
                {
                    run++;
                    if (run == 5)
                        result += 3;
                    else if (run > 5)
                        result += 1;
                }
                else
                {
                    color = modules[y, x];
                    run = 1;
                }
            }
        }

        // Rule 1: runs in columns.
        for (int x = 0; x < size; x++)
        {
            bool color = modules[0, x];
            int run = 1;
            for (int y = 1; y < size; y++)
            {
                if (modules[y, x] == color)
                {
                    run++;
                    if (run == 5)
                        result += 3;
                    else if (run > 5)
                        result += 1;
                }
                else
                {
                    color = modules[y, x];
                    run = 1;
                }
            }
        }

        // Rule 2: 2x2 blocks of same color.
        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool c = modules[y, x];
                if (c == modules[y, x + 1] && c == modules[y + 1, x] && c == modules[y + 1, x + 1])
                    result += 3;
            }
        }

        // Rule 3: finder-like 1:1:3:1:1 patterns (with 4 light on either side).
        static int CountFinderLike(ReadOnlySpan<bool> line)
        {
            int count = 0;
            for (int i = 0; i <= line.Length - 11; i++)
            {
                // 10111010000
                if (line[i] && !line[i + 1] && line[i + 2] && line[i + 3] && line[i + 4] &&
                    !line[i + 5] && line[i + 6] && !line[i + 7] && !line[i + 8] && !line[i + 9] && !line[i + 10])
                    count++;
                // 00001011101
                if (!line[i] && !line[i + 1] && !line[i + 2] && !line[i + 3] && line[i + 4] &&
                    !line[i + 5] && line[i + 6] && line[i + 7] && line[i + 8] && !line[i + 9] && line[i + 10])
                    count++;
            }
            return count;
        }

        bool[] buffer = new bool[size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
                buffer[x] = modules[y, x];
            result += CountFinderLike(buffer) * 40;
        }

        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y < size; y++)
                buffer[y] = modules[y, x];
            result += CountFinderLike(buffer) * 40;
        }

        // Rule 4: balance of dark vs light modules.
        int darkCount = 0;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (modules[y, x])
                    darkCount++;
            }
        }
        int total = size * size;
        int k = (Math.Abs(darkCount * 20 - total * 10) + total - 1) / total - 1;
        if (k > 0)
            result += k * 10;

        return result;
    }
}
