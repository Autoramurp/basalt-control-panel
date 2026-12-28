using System;
using System.Drawing;
using System.Text;

namespace BasaltLauncher
{
    /// <summary>
    /// Minimal, zero-dependency ISO/IEC 18004 QR Code encoder (Byte mode,
    /// Versions 1-14, Error Correction Level M with automatic fallback to L).
    /// Used to render crisp LAN pairing QR codes in pure .NET Framework 4.8.
    /// </summary>
    internal sealed class QrCodeMatrix
    {
        internal int Version { get; private set; }
        internal int Size { get; private set; }
        private readonly bool[,] modules;

        internal QrCodeMatrix(int version, bool[,] modules)
        {
            Version = version;
            this.modules = modules;
            Size = modules.GetLength(0);
        }

        internal bool Get(int row, int col)
        {
            if (row < 0 || row >= Size || col < 0 || col >= Size) return false;
            return modules[row, col];
        }

        /// <summary>
        /// Renders the QR matrix onto a sharp pixel-aligned bitmap with a
        /// standard 4-module white quiet zone so phone cameras scan reliably.
        /// </summary>
        internal Bitmap RenderBitmap(int pixelsPerModule, int quietModules)
        {
            int scale = Math.Max(1, pixelsPerModule);
            int quiet = Math.Max(2, quietModules);
            int totalModules = Size + quiet * 2;
            int dim = totalModules * scale;
            var bmp = new Bitmap(dim, dim);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                using (var brush = new SolidBrush(Color.FromArgb(18, 22, 28)))
                {
                    for (int r = 0; r < Size; r++)
                    {
                        for (int c = 0; c < Size; c++)
                        {
                            if (modules[r, c])
                            {
                                g.FillRectangle(brush, (c + quiet) * scale, (r + quiet) * scale, scale, scale);
                            }
                        }
                    }
                }
            }
            return bmp;
        }
    }

    internal static class QrCodeEncoder
    {
        private const int MaxVersion = 14;

        // ISO/IEC 18004 Table 9 for versions 1..14 (index 0 unused)
        private static readonly int[] EccPerBlockL =
            { 0, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30 };
        private static readonly int[] NumBlocksL =
            { 0, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4 };

        private static readonly int[] EccPerBlockM =
            { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24 };
        private static readonly int[] NumBlocksM =
            { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9 };

        internal static QrCodeMatrix Encode(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text ?? "");
            // Prefer Error Correction Level M (15% recovery), fallback to Level L (7%) for very long payloads.
            int version;
            bool levelL = false;
            if (!TryPickVersion(data.Length, false, out version))
            {
                levelL = true;
                if (!TryPickVersion(data.Length, true, out version))
                {
                    throw new ArgumentException("QR payload exceeds maximum supported length.");
                }
            }
            return EncodeBytes(data, version, levelL);
        }

        private static bool TryPickVersion(int byteCount, bool levelL, out int version)
        {
            for (int v = 1; v <= MaxVersion; v++)
            {
                int dataCodewords = DataCodewordCount(v, levelL);
                int countBits = v <= 9 ? 8 : 16;
                int neededBits = 4 + countBits + byteCount * 8;
                if (neededBits <= dataCodewords * 8)
                {
                    version = v;
                    return true;
                }
            }
            version = 0;
            return false;
        }

        internal static int RawCodewordCount(int version)
        {
            int modules = (16 * version + 128) * version + 64;
            if (version >= 2)
            {
                int numAlign = version / 7 + 2;
                modules -= (25 * numAlign - 10) * numAlign - 55;
                if (version >= 7) modules -= 36;
            }
            return modules / 8;
        }

        internal static int DataCodewordCount(int version, bool levelL)
        {
            int ecc = levelL ? EccPerBlockL[version] : EccPerBlockM[version];
            int blocks = levelL ? NumBlocksL[version] : NumBlocksM[version];
            return RawCodewordCount(version) - ecc * blocks;
        }

        private static QrCodeMatrix EncodeBytes(byte[] payload, int version, bool levelL)
        {
            int dataCap = DataCodewordCount(version, levelL);
            byte[] dataCodewords = BuildDataCodewords(payload, version, dataCap);
            byte[] finalCodewords = AddEccAndInterleave(dataCodewords, version, levelL);

            int size = version * 4 + 17;
            bool[,] isFunction = new bool[size, size];
            bool[,] modules = new bool[size, size];

            DrawFunctionPatterns(modules, isFunction, version, size);
            DrawCodewords(modules, isFunction, finalCodewords, size);

            int bestMask = 0;
            int bestPenalty = int.MaxValue;
            bool[,] bestModules = null;
            int ecFormatBits = levelL ? 1 : 0; // L=01, M=00

            for (int mask = 0; mask < 8; mask++)
            {
                bool[,] candidate = (bool[,])modules.Clone();
                ApplyMask(candidate, isFunction, mask, size);
                DrawFormatBits(candidate, ecFormatBits, mask, size);
                int penalty = ComputePenalty(candidate, size);
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestMask = mask;
                    bestModules = candidate;
                }
            }

            if (bestModules == null)
            {
                ApplyMask(modules, isFunction, bestMask, size);
                DrawFormatBits(modules, ecFormatBits, bestMask, size);
                bestModules = modules;
            }
            return new QrCodeMatrix(version, bestModules);
        }

        private static byte[] BuildDataCodewords(byte[] payload, int version, int dataCap)
        {
            int totalBits = dataCap * 8;
            bool[] bits = new bool[totalBits];
            int pos = 0;

            // Byte mode indicator: 0100
            AppendBits(bits, ref pos, 0x4, 4);
            // Character count indicator
            int countBits = version <= 9 ? 8 : 16;
            AppendBits(bits, ref pos, payload.Length, countBits);
            for (int i = 0; i < payload.Length; i++)
            {
                AppendBits(bits, ref pos, payload[i], 8);
            }
            // Terminator (up to 4 zero bits)
            int term = Math.Min(4, totalBits - pos);
            pos += term;
            // Pad to byte boundary
            int rem = pos % 8;
            if (rem != 0) pos += 8 - rem;

            byte[] result = new byte[dataCap];
            int byteIndex = 0;
            for (int i = 0; i < pos; i += 8)
            {
                int val = 0;
                for (int b = 0; b < 8; b++)
                {
                    val = (val << 1) | (bits[i + b] ? 1 : 0);
                }
                result[byteIndex++] = (byte)val;
            }
            byte pad = 0xEC;
            while (byteIndex < dataCap)
            {
                result[byteIndex++] = pad;
                pad = pad == 0xEC ? (byte)0x11 : (byte)0xEC;
            }
            return result;
        }

        private static void AppendBits(bool[] target, ref int pos, int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                target[pos++] = ((value >> i) & 1) != 0;
            }
        }

        private static byte[] AddEccAndInterleave(byte[] data, int version, bool levelL)
        {
            int totalCodewords = RawCodewordCount(version);
            int eccLen = levelL ? EccPerBlockL[version] : EccPerBlockM[version];
            int numBlocks = levelL ? NumBlocksL[version] : NumBlocksM[version];
            int numShortBlocks = numBlocks - (totalCodewords % numBlocks);
            int shortBlockTotalLen = totalCodewords / numBlocks;
            int shortDataLen = shortBlockTotalLen - eccLen;

            byte[] gen = ReedSolomonGenerator(eccLen);
            byte[][] dataBlocks = new byte[numBlocks][];
            byte[][] eccBlocks = new byte[numBlocks][];
            int offset = 0;
            for (int b = 0; b < numBlocks; b++)
            {
                int len = shortDataLen + (b < numShortBlocks ? 0 : 1);
                byte[] block = new byte[len];
                Buffer.BlockCopy(data, offset, block, 0, len);
                offset += len;
                dataBlocks[b] = block;
                eccBlocks[b] = ReedSolomonRemainder(block, gen);
            }

            byte[] result = new byte[totalCodewords];
            int outIdx = 0;
            int maxDataLen = shortDataLen + (numShortBlocks < numBlocks ? 1 : 0);
            for (int i = 0; i < maxDataLen; i++)
            {
                for (int b = 0; b < numBlocks; b++)
                {
                    if (i < dataBlocks[b].Length)
                    {
                        result[outIdx++] = dataBlocks[b][i];
                    }
                }
            }
            for (int i = 0; i < eccLen; i++)
            {
                for (int b = 0; b < numBlocks; b++)
                {
                    result[outIdx++] = eccBlocks[b][i];
                }
            }
            return result;
        }

        internal static byte[] ReedSolomonGenerator(int degree)
        {
            byte[] coef = new byte[degree];
            coef[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    coef[j] = GfMultiply(coef[j], (byte)root);
                    if (j + 1 < degree)
                    {
                        coef[j] ^= coef[j + 1];
                    }
                }
                root = GfMultiply((byte)root, 0x02);
            }
            return coef;
        }

        internal static byte[] ReedSolomonRemainder(byte[] data, byte[] generator)
        {
            byte[] rem = new byte[generator.Length];
            for (int i = 0; i < data.Length; i++)
            {
                byte factor = (byte)(data[i] ^ rem[0]);
                for (int j = 0; j < rem.Length - 1; j++)
                {
                    rem[j] = rem[j + 1];
                }
                rem[rem.Length - 1] = 0;
                for (int j = 0; j < generator.Length; j++)
                {
                    rem[j] ^= GfMultiply(generator[j], factor);
                }
            }
            return rem;
        }

        private static byte GfMultiply(byte x, byte y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return (byte)z;
        }

        private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, int version, int size)
        {
            // Timing patterns
            for (int i = 0; i < size; i++)
            {
                SetFunction(modules, isFunction, 6, i, (i & 1) == 0);
                SetFunction(modules, isFunction, i, 6, (i & 1) == 0);
            }

            // 3 Finder patterns + separators
            DrawFinderPattern(modules, isFunction, 3, 3, size);
            DrawFinderPattern(modules, isFunction, 3, size - 4, size);
            DrawFinderPattern(modules, isFunction, size - 4, 3, size);

            // Alignment patterns
            int[] alignPos = AlignmentCenters(version, size);
            for (int i = 0; i < alignPos.Length; i++)
            {
                for (int j = 0; j < alignPos.Length; j++)
                {
                    bool corner = (i == 0 && j == 0) ||
                        (i == 0 && j == alignPos.Length - 1) ||
                        (i == alignPos.Length - 1 && j == 0);
                    if (!corner)
                    {
                        DrawAlignmentPattern(modules, isFunction, alignPos[i], alignPos[j]);
                    }
                }
            }

            // Reserve format info areas (filled per mask later) + always-dark module
            for (int i = 0; i <= 5; i++)
            {
                SetFunction(modules, isFunction, i, 8, false);
                SetFunction(modules, isFunction, 8, i, false);
            }
            SetFunction(modules, isFunction, 7, 8, false);
            SetFunction(modules, isFunction, 8, 7, false);
            SetFunction(modules, isFunction, 8, 8, false);
            for (int i = 0; i < 8; i++)
            {
                SetFunction(modules, isFunction, 8, size - 1 - i, false);
            }
            for (int i = 0; i < 7; i++)
            {
                SetFunction(modules, isFunction, size - 1 - i, 8, false);
            }
            SetFunction(modules, isFunction, size - 8, 8, true);

            // Version info blocks for version >= 7
            if (version >= 7)
            {
                int bits = VersionInfoBits(version);
                for (int i = 0; i < 18; i++)
                {
                    bool bit = ((bits >> i) & 1) != 0;
                    int a = size - 11 + (i % 3);
                    int b = i / 3;
                    SetFunction(modules, isFunction, a, b, bit);
                    SetFunction(modules, isFunction, b, a, bit);
                }
            }
        }

        private static void SetFunction(bool[,] modules, bool[,] isFunction, int row, int col, bool dark)
        {
            modules[row, col] = dark;
            isFunction[row, col] = true;
        }

        private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int centerRow, int centerCol, int size)
        {
            for (int dr = -4; dr <= 4; dr++)
            {
                for (int dc = -4; dc <= 4; dc++)
                {
                    int r = centerRow + dr;
                    int c = centerCol + dc;
                    if (r < 0 || r >= size || c < 0 || c >= size) continue;
                    int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                    bool dark = dist != 2 && dist != 4;
                    SetFunction(modules, isFunction, r, c, dark);
                }
            }
        }

        private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int centerRow, int centerCol)
        {
            for (int dr = -2; dr <= 2; dr++)
            {
                for (int dc = -2; dc <= 2; dc++)
                {
                    int dist = Math.Max(Math.Abs(dr), Math.Abs(dc));
                    SetFunction(modules, isFunction, centerRow + dr, centerCol + dc, dist != 1);
                }
            }
        }

        private static int[] AlignmentCenters(int version, int size)
        {
            if (version <= 1) return new int[0];
            int numAlign = version / 7 + 2;
            int step = version == 32 ? 26 : ((version * 4 + numAlign * 2 + 1) / (numAlign * 2 - 2)) * 2;
            int[] result = new int[numAlign];
            result[0] = 6;
            for (int i = numAlign - 1, pos = size - 7; i >= 1; i--, pos -= step)
            {
                result[i] = pos;
            }
            return result;
        }

        private static void DrawCodewords(bool[,] modules, bool[,] isFunction, byte[] data, int size)
        {
            int bitIdx = 0;
            int totalBits = data.Length * 8;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < size; vert++)
                {
                    bool upward = ((right + 1) & 2) == 0;
                    int row = upward ? (size - 1 - vert) : vert;
                    for (int j = 0; j < 2; j++)
                    {
                        int col = right - j;
                        if (isFunction[row, col]) continue;
                        bool dark = false;
                        if (bitIdx < totalBits)
                        {
                            dark = ((data[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                            bitIdx++;
                        }
                        modules[row, col] = dark;
                    }
                }
            }
        }

        private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask, int size)
        {
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    if (isFunction[r, c]) continue;
                    bool invert;
                    switch (mask)
                    {
                        case 0: invert = ((r + c) % 2) == 0; break;
                        case 1: invert = (r % 2) == 0; break;
                        case 2: invert = (c % 3) == 0; break;
                        case 3: invert = ((r + c) % 3) == 0; break;
                        case 4: invert = (((r / 2) + (c / 3)) % 2) == 0; break;
                        case 5: invert = ((r * c) % 2 + (r * c) % 3) == 0; break;
                        case 6: invert = ((((r * c) % 2 + (r * c) % 3) % 2)) == 0; break;
                        default: invert = ((((r + c) % 2 + (r * c) % 3) % 2)) == 0; break;
                    }
                    if (invert) modules[r, c] = !modules[r, c];
                }
            }
        }

        internal static int FormatInfoBits(int ecLevelBits, int mask)
        {
            int data = (ecLevelBits << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++)
            {
                rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            }
            return ((data << 10) | rem) ^ 0x5412;
        }

        internal static int VersionInfoBits(int version)
        {
            int rem = version;
            for (int i = 0; i < 12; i++)
            {
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            }
            return (version << 12) | rem;
        }

        private static void DrawFormatBits(bool[,] modules, int ecLevelBits, int mask, int size)
        {
            int bits = FormatInfoBits(ecLevelBits, mask);
            // Copy 1 (around top-left finder): bit 0 at (0,8) .. bit 14 at (8,0)
            for (int i = 0; i <= 5; i++) modules[i, 8] = ((bits >> i) & 1) != 0;
            modules[7, 8] = ((bits >> 6) & 1) != 0;
            modules[8, 8] = ((bits >> 7) & 1) != 0;
            modules[8, 7] = ((bits >> 8) & 1) != 0;
            for (int i = 9; i < 15; i++) modules[8, 14 - i] = ((bits >> i) & 1) != 0;

            // Copy 2 (top-right and bottom-left): bit 0 at (8, size-1) .. bit 14 at (size-1, 8)
            for (int i = 0; i < 8; i++) modules[8, size - 1 - i] = ((bits >> i) & 1) != 0;
            for (int i = 8; i < 15; i++) modules[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
            modules[size - 8, 8] = true; // Always dark module
        }

        private static int ComputePenalty(bool[,] m, int size)
        {
            int penalty = 0;
            // Rule 1: 5+ consecutive same-color modules in rows/cols
            for (int r = 0; r < size; r++)
            {
                int run = 1;
                for (int c = 1; c < size; c++)
                {
                    if (m[r, c] == m[r, c - 1])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty += 1;
                    }
                    else run = 1;
                }
            }
            for (int c = 0; c < size; c++)
            {
                int run = 1;
                for (int r = 1; r < size; r++)
                {
                    if (m[r, c] == m[r - 1, c])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty += 1;
                    }
                    else run = 1;
                }
            }

            // Rule 2: 2x2 blocks of same color
            for (int r = 0; r < size - 1; r++)
            {
                for (int c = 0; c < size - 1; c++)
                {
                    bool color = m[r, c];
                    if (color == m[r, c + 1] && color == m[r + 1, c] && color == m[r + 1, c + 1])
                    {
                        penalty += 3;
                    }
                }
            }

            // Rule 3: Finder-like 1:1:3:1:1 patterns flanked by 4 light modules
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c <= size - 11; c++)
                {
                    if (MatchesFinderLikeRow(m, r, c)) penalty += 40;
                }
            }
            for (int c = 0; c < size; c++)
            {
                for (int r = 0; r <= size - 11; r++)
                {
                    if (MatchesFinderLikeCol(m, r, c)) penalty += 40;
                }
            }

            // Rule 4: Dark/light balance
            int dark = 0;
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    if (m[r, c]) dark++;
                }
            }
            int total = size * size;
            int k = Math.Abs(dark * 20 - total * 10) / total;
            penalty += k * 10;
            return penalty;
        }

        private static bool MatchesFinderLikeRow(bool[,] m, int r, int c)
        {
            bool a = m[r, c] && !m[r, c + 1] && m[r, c + 2] && m[r, c + 3] && m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] &&
                     !m[r, c + 7] && !m[r, c + 8] && !m[r, c + 9] && !m[r, c + 10];
            bool b = !m[r, c] && !m[r, c + 1] && !m[r, c + 2] && !m[r, c + 3] &&
                     m[r, c + 4] && !m[r, c + 5] && m[r, c + 6] && m[r, c + 7] && m[r, c + 8] && !m[r, c + 9] && m[r, c + 10];
            return a || b;
        }

        private static bool MatchesFinderLikeCol(bool[,] m, int r, int c)
        {
            bool a = m[r, c] && !m[r + 1, c] && m[r + 2, c] && m[r + 3, c] && m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] &&
                     !m[r + 7, c] && !m[r + 8, c] && !m[r + 9, c] && !m[r + 10, c];
            bool b = !m[r, c] && !m[r + 1, c] && !m[r + 2, c] && !m[r + 3, c] &&
                     m[r + 4, c] && !m[r + 5, c] && m[r + 6, c] && m[r + 7, c] && m[r + 8, c] && !m[r + 9, c] && m[r + 10, c];
            return a || b;
        }
    }
}
