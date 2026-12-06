using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AirbnbBooking.Services
{
    /// <summary>
    /// Self-contained ISO/IEC 18004 QR Code (Byte Mode, ECC Level M, Versions 1–6) + PNG generator.
    /// Zero external NuGet or network dependencies — 100% offline-safe for email CID & file attachments.
    /// </summary>
    public static class QrCodePngGenerator
    {
        // (Version, TotalDataCodewords, EcCodewordsPerBlock, NumBlocks) for ECC Level M (Versions 1..6)
        private static readonly (int Version, int TotalData, int EcPerBlock, int Blocks)[] SpecTable =
        [
            (1, 16, 10, 1),
            (2, 28, 16, 1),
            (3, 44, 26, 1),
            (4, 64, 18, 2),
            (5, 86, 24, 2),
            (6, 108, 16, 4)
        ];

        public static byte[] GeneratePng(string text, int scale = 10, int quietZoneModules = 4)
        {
            if (string.IsNullOrWhiteSpace(text))
                text = "STAYNEST";

            byte[] payload = Encoding.UTF8.GetBytes(text.Trim());
            if (payload.Length > 106)
                payload = payload[..106];

            bool[,] modules = EncodeQrMatrix(payload);
            return RenderPng(modules, Math.Clamp(scale, 4, 20), Math.Clamp(quietZoneModules, 2, 8));
        }

        private static bool[,] EncodeQrMatrix(byte[] payload)
        {
            // Mode indicator (4 bits = 0100) + character count (8 bits for V1..9) = 12 bits -> +2 bytes overhead
            var spec = SpecTable.First(s => payload.Length + 2 <= s.TotalData);
            int version = spec.Version;
            int size = 17 + 4 * version;

            byte[] dataCodewords = BuildDataCodewords(payload, spec.TotalData);
            byte[] finalCodewords = BuildInterleavedCodewords(dataCodewords, spec.Blocks, spec.EcPerBlock);

            // Build base function-pattern template & mask reservation map
            var baseModules = new bool[size, size];
            var isFunction = new bool[size, size];
            DrawFunctionPatterns(baseModules, isFunction, version, size);

            // Place data + EC bits in standard upward/downward 2-column zigzag
            PlaceCodewords(baseModules, isFunction, finalCodewords, size);

            // Choose optimal mask (0..7) with lowest ISO penalty score
            bool[,]? bestMatrix = null;
            int bestPenalty = int.MaxValue;

            for (int mask = 0; mask < 8; mask++)
            {
                var candidate = (bool[,])baseModules.Clone();
                ApplyMask(candidate, isFunction, mask, size);
                DrawFormatBits(candidate, mask, size);

                int penalty = ComputePenalty(candidate, size);
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestMatrix = candidate;
                }
            }

            return bestMatrix!;
        }

        private static byte[] BuildDataCodewords(byte[] payload, int totalDataCodewords)
        {
            var bits = new List<bool>(totalDataCodewords * 8);

            // Byte mode indicator: 0100
            AppendBits(bits, 0b0100, 4);
            // Byte count (8 bits for versions 1..9)
            AppendBits(bits, payload.Length, 8);
            foreach (byte b in payload)
            {
                AppendBits(bits, b, 8);
            }

            int capacityBits = totalDataCodewords * 8;
            int terminator = Math.Min(4, capacityBits - bits.Count);
            AppendBits(bits, 0, terminator);

            while (bits.Count % 8 != 0)
                bits.Add(false);

            byte[] padBytes = [0xEC, 0x11];
            int padIdx = 0;
            while (bits.Count < capacityBits)
            {
                AppendBits(bits, padBytes[padIdx % 2], 8);
                padIdx++;
            }

            byte[] result = new byte[totalDataCodewords];
            for (int i = 0; i < bits.Count; i++)
            {
                if (bits[i])
                    result[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            }
            return result;
        }

        private static void AppendBits(List<bool> bits, int val, int len)
        {
            for (int i = len - 1; i >= 0; i--)
                bits.Add(((val >> i) & 1) != 0);
        }

        private static byte[] BuildInterleavedCodewords(byte[] data, int numBlocks, int ecPerBlock)
        {
            int dataPerBlock = data.Length / numBlocks;
            byte[] generator = BuildReedSolomonGenerator(ecPerBlock);

            var dataBlocks = new byte[numBlocks][];
            var ecBlocks = new byte[numBlocks][];

            for (int b = 0; b < numBlocks; b++)
            {
                dataBlocks[b] = new byte[dataPerBlock];
                Array.Copy(data, b * dataPerBlock, dataBlocks[b], 0, dataPerBlock);
                ecBlocks[b] = ComputeReedSolomonRemainder(dataBlocks[b], generator, ecPerBlock);
            }

            var output = new List<byte>(data.Length + numBlocks * ecPerBlock);
            for (int i = 0; i < dataPerBlock; i++)
                for (int b = 0; b < numBlocks; b++)
                    output.Add(dataBlocks[b][i]);

            for (int i = 0; i < ecPerBlock; i++)
                for (int b = 0; b < numBlocks; b++)
                    output.Add(ecBlocks[b][i]);

            return output.ToArray();
        }

        private static byte[] BuildReedSolomonGenerator(int degree)
        {
            byte[] result = new byte[degree];
            result[degree - 1] = 1;
            byte root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    result[j] = GfMultiply(result[j], root);
                    if (j + 1 < degree)
                        result[j] ^= result[j + 1];
                }
                root = GfMultiply(root, 0x02);
            }
            return result;
        }

        private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] generator, int degree)
        {
            byte[] result = new byte[degree];
            foreach (byte b in data)
            {
                byte factor = (byte)(b ^ result[0]);
                Array.Copy(result, 1, result, 0, degree - 1);
                result[degree - 1] = 0;
                for (int i = 0; i < degree; i++)
                    result[i] ^= GfMultiply(generator[i], factor);
            }
            return result;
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
                SetFunctionModule(modules, isFunction, 6, i, i % 2 == 0);
                SetFunctionModule(modules, isFunction, i, 6, i % 2 == 0);
            }

            // 3 Finder patterns + separators (top-left, top-right, bottom-left)
            DrawFinderPattern(modules, isFunction, 3, 3, size);
            DrawFinderPattern(modules, isFunction, size - 4, 3, size);
            DrawFinderPattern(modules, isFunction, 3, size - 4, size);

            // Single alignment pattern at (size - 7, size - 7) for Versions 2..6
            if (version >= 2)
            {
                DrawAlignmentPattern(modules, isFunction, size - 7, size - 7);
            }

            // Reserve format info bits (drawn per mask) + dark module
            DrawFormatReserved(modules, isFunction, size);
        }

        private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int cx, int cy, int size)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x >= 0 && x < size && y >= 0 && y < size)
                    {
                        int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        SetFunctionModule(modules, isFunction, x, y, dist != 2 && dist != 4);
                    }
                }
            }
        }

        private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int cx, int cy)
        {
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    SetFunctionModule(modules, isFunction, cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                }
            }
        }

        private static void DrawFormatReserved(bool[,] modules, bool[,] isFunction, int size)
        {
            for (int i = 0; i <= 8; i++)
            {
                if (i != 6)
                {
                    SetFunctionModule(modules, isFunction, 8, i, false);
                    SetFunctionModule(modules, isFunction, i, 8, false);
                }
            }
            for (int i = 0; i < 8; i++)
            {
                SetFunctionModule(modules, isFunction, size - 1 - i, 8, false);
            }
            for (int i = 0; i < 7; i++)
            {
                SetFunctionModule(modules, isFunction, 8, size - 7 + i, false);
            }
            // Always-dark module at (8, 4*V + 9) == (8, size - 8)
            SetFunctionModule(modules, isFunction, 8, size - 8, true);
        }

        private static void DrawFormatBits(bool[,] modules, int mask, int size)
        {
            // ECC Level M indicator = 00
            int data = (0b00 << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++)
                rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = ((data << 10) | rem) ^ 0x5412;

            // Copy 1: around top-left finder
            for (int i = 0; i <= 5; i++) modules[8, i] = GetBit(bits, i);
            modules[8, 7] = GetBit(bits, 6);
            modules[8, 8] = GetBit(bits, 7);
            modules[7, 8] = GetBit(bits, 8);
            for (int i = 9; i < 15; i++) modules[14 - i, 8] = GetBit(bits, i);

            // Copy 2: bottom-left & top-right
            for (int i = 0; i < 8; i++) modules[size - 1 - i, 8] = GetBit(bits, i);
            for (int i = 8; i < 15; i++) modules[8, size - 15 + i] = GetBit(bits, i);
            modules[8, size - 8] = true;
        }

        private static bool GetBit(int val, int i) => ((val >> i) & 1) != 0;

        private static void SetFunctionModule(bool[,] modules, bool[,] isFunction, int x, int y, bool dark)
        {
            modules[x, y] = dark;
            isFunction[x, y] = true;
        }

        private static void PlaceCodewords(bool[,] modules, bool[,] isFunction, byte[] codewords, int size)
        {
            int bitIdx = 0;
            int totalBits = codewords.Length * 8;

            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? size - 1 - vert : vert;
                        if (!isFunction[x, y] && bitIdx < totalBits)
                        {
                            modules[x, y] = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                            bitIdx++;
                        }
                    }
                }
            }
        }

        private static void ApplyMask(bool[,] modules, bool[,] isFunction, int mask, int size)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (isFunction[x, y]) continue;
                    bool invert = mask switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => (y / 2 + x / 3) % 2 == 0,
                        5 => (x * y) % 2 + (x * y) % 3 == 0,
                        6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                        _ => ((x + y) % 2 + (x * y) % 3) % 2 == 0
                    };
                    if (invert) modules[x, y] = !modules[x, y];
                }
            }
        }

        private static int ComputePenalty(bool[,] modules, int size)
        {
            int penalty = 0;

            // Rule 1: 5+ consecutive same-color modules in row/col
            for (int y = 0; y < size; y++)
            {
                int run = 1;
                for (int x = 1; x < size; x++)
                {
                    if (modules[x, y] == modules[x - 1, y])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty++;
                    }
                    else run = 1;
                }
            }
            for (int x = 0; x < size; x++)
            {
                int run = 1;
                for (int y = 1; y < size; y++)
                {
                    if (modules[x, y] == modules[x, y - 1])
                    {
                        run++;
                        if (run == 5) penalty += 3;
                        else if (run > 5) penalty++;
                    }
                    else run = 1;
                }
            }

            // Rule 2: 2x2 solid blocks
            for (int y = 0; y < size - 1; y++)
            {
                for (int x = 0; x < size - 1; x++)
                {
                    bool c = modules[x, y];
                    if (c == modules[x + 1, y] && c == modules[x, y + 1] && c == modules[x + 1, y + 1])
                        penalty += 3;
                }
            }

            return penalty;
        }

        private static byte[] RenderPng(bool[,] modules, int scale, int quietZone)
        {
            int qrSize = modules.GetLength(0);
            int imgSize = (qrSize + quietZone * 2) * scale;

            // RGB 24-bit scanlines (1 filter byte + 3 * imgSize bytes per row)
            // Dark = #111827 (17, 24, 39), Light = #FFFFFF (255, 255, 255)
            int stride = 1 + imgSize * 3;
            byte[] rawScanlines = new byte[stride * imgSize];

            for (int py = 0; py < imgSize; py++)
            {
                int rowOffset = py * stride;
                rawScanlines[rowOffset] = 0; // Filter type 0 (None)
                int my = py / scale - quietZone;

                for (int px = 0; px < imgSize; px++)
                {
                    int mx = px / scale - quietZone;
                    bool dark = mx >= 0 && mx < qrSize && my >= 0 && my < qrSize && modules[mx, my];
                    int idx = rowOffset + 1 + px * 3;
                    if (dark)
                    {
                        rawScanlines[idx] = 17;
                        rawScanlines[idx + 1] = 24;
                        rawScanlines[idx + 2] = 39;
                    }
                    else
                    {
                        rawScanlines[idx] = 255;
                        rawScanlines[idx + 1] = 255;
                        rawScanlines[idx + 2] = 255;
                    }
                }
            }

            using var ms = new MemoryStream();
            // PNG 8-byte signature
            ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

            // IHDR chunk (13 bytes)
            byte[] ihdr = new byte[13];
            BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)imgSize);
            BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)imgSize);
            ihdr[8] = 8;  // 8-bit depth
            ihdr[9] = 2;  // Color type 2 = Truecolor RGB
            ihdr[10] = 0; // Compression
            ihdr[11] = 0; // Filter
            ihdr[12] = 0; // Interlace
            WritePngChunk(ms, "IHDR"u8, ihdr);

            // IDAT chunk (Zlib-compressed scanlines)
            using (var idatStream = new MemoryStream())
            {
                using (var zlib = new ZLibStream(idatStream, CompressionLevel.Fastest, leaveOpen: true))
                {
                    zlib.Write(rawScanlines, 0, rawScanlines.Length);
                }
                WritePngChunk(ms, "IDAT"u8, idatStream.ToArray());
            }

            // IEND chunk
            WritePngChunk(ms, "IEND"u8, []);
            return ms.ToArray();
        }

        private static void WritePngChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> lenBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(lenBytes, (uint)data.Length);
            stream.Write(lenBytes);
            stream.Write(type);
            if (data.Length > 0) stream.Write(data);

            uint crc = ComputeCrc32(type, data);
            Span<byte> crcBytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
            stream.Write(crcBytes);
        }

        private static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in type) crc = StepCrc32(crc, b);
            foreach (byte b in data) crc = StepCrc32(crc, b);
            return ~crc;
        }

        private static uint StepCrc32(uint crc, byte b)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            return crc;
        }
    }
}
