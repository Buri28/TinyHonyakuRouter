// zstd の展開（RFC 8878）。内蔵モデルの取得（Mozilla Remote Settings の添付ファイルは zstd）で使う。
// Python 版は Node.js の zlib.zstdDecompressSync で展開していた。C# 版は Node.js を持たず、.NET Framework・WebView2
// （DecompressionStream）にも zstd が無いため、ここで展開する。辞書は使わない（Remote Settings の添付ファイルは辞書なし）。
// 展開した結果は呼ぶ側が大きさと sha256 で照合するので、ここではフレームのチェックサム（xxHash64）を確かめない。
using System;
using System.IO;

namespace TinyHonyakuRouter.Util
{
    sealed class ZstdException : Exception
    {
        public ZstdException(string message) : base(message) { }
    }

    static class Zstd
    {
        const uint Magic = 0xFD2FB528;

        /// <summary>zstd のファイルを展開して output に書く。壊れたデータは ZstdException。</summary>
        public static void Decompress(byte[] input, Stream output, Func<bool> cancelled = null)
        {
            var position = 0;
            while (position < input.Length)
            {
                if (cancelled != null && cancelled()) throw new OperationCanceledException();
                if (input.Length - position < 4) throw new ZstdException("truncated frame");
                var magic = BitConverter.ToUInt32(input, position);
                if ((magic & 0xFFFFFFF0) == 0x184D2A50)
                {
                    // 読み飛ばすフレーム
                    if (input.Length - position < 8) throw new ZstdException("truncated skippable frame");
                    var size = BitConverter.ToUInt32(input, position + 4);
                    position = checked(position + 8 + (int)size);
                    continue;
                }
                if (magic != Magic) throw new ZstdException("not a zstd frame");
                position = new Frame(input, position + 4, output, cancelled).Decode();
            }
        }

        public static byte[] Decompress(byte[] input)
        {
            using (var output = new MemoryStream())
            {
                Decompress(input, output);
                return output.ToArray();
            }
        }

        static int HighBit(uint value)
        {
            var bit = -1;
            while (value != 0) { value >>= 1; bit++; }
            return bit;
        }

        // ---- 後ろから読むビット列（ハフマン・FSE の本体）

        sealed class BackwardBits
        {
            readonly byte[] data;
            readonly int start;
            long offset;  // まだ読んでいないビットの数（0 を下回ったら、足りない分は 0 として読む）

            public BackwardBits(byte[] data, int start, int length)
            {
                if (length <= 0) throw new ZstdException("empty bitstream");
                var last = data[start + length - 1];
                if (last == 0) throw new ZstdException("bitstream without end mark");
                this.data = data;
                this.start = start;
                offset = (long)(length - 1) * 8 + HighBit(last);
            }

            public long Remaining => offset;

            public uint Read(int bits)
            {
                if (bits == 0) return 0;
                offset -= bits;
                long from = offset;
                var count = bits;
                var shift = 0;
                if (from < 0)
                {
                    shift = (int)-from;
                    if (shift >= bits) return 0;
                    count -= shift;
                    from = 0;
                }
                // from から count ビット（count は 32 まで）。必要なバイトだけを下位から並べて取り出す。
                var first = (int)(from >> 3);
                var lastByte = (int)((from + count - 1) >> 3);
                ulong word = 0;
                for (var i = lastByte; i >= first; i--) word = (word << 8) | data[start + i];
                var value = (uint)((word >> (int)(from & 7)) & ((1UL << count) - 1));
                return value << shift;
            }
        }

        // ---- 前から読むビット列（FSE の表の記述）

        sealed class ForwardBits
        {
            readonly byte[] data;
            readonly int start, end;
            long bit;

            public ForwardBits(byte[] data, int start, int end)
            {
                this.data = data;
                this.start = start;
                this.end = end;
            }

            public uint Read(int bits)
            {
                uint value = 0;
                for (var i = 0; i < bits; i++, bit++)
                {
                    var index = start + (int)(bit >> 3);
                    if (index >= end) throw new ZstdException("truncated table description");
                    if (((data[index] >> (int)(bit & 7)) & 1) != 0) value |= 1u << i;
                }
                return value;
            }

            public void Rewind(int bits) => bit -= bits;

            public int BytesUsed => (int)((bit + 7) >> 3);
        }

        // ---- FSE の表

        sealed class FseTable
        {
            public int AccuracyLog;
            public byte[] Symbols;
            public byte[] Bits;
            public int[] Base;

            public static FseTable Rle(byte symbol) => new FseTable
            {
                AccuracyLog = 0, Symbols = new[] { symbol }, Bits = new byte[1], Base = new int[1],
            };

            public static FseTable FromCounts(short[] counts, int symbolCount, int accuracyLog)
            {
                var size = 1 << accuracyLog;
                var table = new FseTable
                {
                    AccuracyLog = accuracyLog, Symbols = new byte[size], Bits = new byte[size], Base = new int[size],
                };
                var next = new int[symbolCount];
                var high = size;
                for (var s = 0; s < symbolCount; s++)
                {
                    if (counts[s] == -1)
                    {
                        table.Symbols[--high] = (byte)s;
                        next[s] = 1;
                    }
                    else next[s] = counts[s];
                }
                int position = 0, step = (size >> 1) + (size >> 3) + 3, mask = size - 1;
                for (var s = 0; s < symbolCount; s++)
                {
                    for (var i = 0; i < counts[s]; i++)
                    {
                        table.Symbols[position] = (byte)s;
                        do position = (position + step) & mask; while (position >= high);
                    }
                }
                if (position != 0) throw new ZstdException("bad FSE distribution");
                for (var i = 0; i < size; i++)
                {
                    var s = table.Symbols[i];
                    var state = next[s]++;
                    var bits = accuracyLog - HighBit((uint)state);
                    table.Bits[i] = (byte)bits;
                    table.Base[i] = (state << bits) - size;
                }
                return table;
            }

            /// <summary>表の記述を読む。読んだバイト数を返す。</summary>
            public static FseTable Read(byte[] data, int start, int end, int maxAccuracyLog, int maxSymbol, out int used)
            {
                var bits = new ForwardBits(data, start, end);
                var accuracyLog = (int)bits.Read(4) + 5;
                if (accuracyLog > maxAccuracyLog) throw new ZstdException("FSE accuracy too large");
                var counts = new short[maxSymbol + 1];
                var remaining = (1 << accuracyLog) + 1;
                var symbol = 0;
                while (remaining > 1 && symbol <= maxSymbol)
                {
                    var width = HighBit((uint)remaining) + 1;
                    var value = (int)bits.Read(width);
                    var lowMask = (1 << (width - 1)) - 1;
                    var threshold = (1 << width) - 1 - remaining;
                    if ((value & lowMask) < threshold)
                    {
                        bits.Rewind(1);
                        value &= lowMask;
                    }
                    else if (value > lowMask)
                    {
                        value -= threshold;
                    }
                    var probability = value - 1;
                    remaining -= Math.Abs(probability);
                    counts[symbol++] = (short)probability;
                    if (probability == 0)
                    {
                        while (true)
                        {
                            var repeat = (int)bits.Read(2);
                            for (var i = 0; i < repeat && symbol <= maxSymbol; i++) counts[symbol++] = 0;
                            if (repeat != 3) break;
                        }
                    }
                }
                if (remaining != 1 || symbol > maxSymbol + 1) throw new ZstdException("bad FSE table description");
                used = bits.BytesUsed;
                return FromCounts(counts, symbol, accuracyLog);
            }
        }

        struct FseState
        {
            int state;
            FseTable table;

            public void Init(FseTable fse, BackwardBits bits)
            {
                table = fse;
                state = (int)bits.Read(fse.AccuracyLog);
            }

            public byte Symbol => table.Symbols[state];

            public void Update(BackwardBits bits)
            {
                var count = table.Bits[state];
                state = table.Base[state] + (int)bits.Read(count);
            }
        }

        // ---- ハフマン

        sealed class Huffman
        {
            public int MaxBits;
            public byte[] Symbols;
            public byte[] Bits;

            public static Huffman Read(byte[] data, int start, int end, out int used)
            {
                if (start >= end) throw new ZstdException("truncated Huffman header");
                int header = data[start];
                var weights = new byte[256];
                int count;
                if (header < 128)
                {
                    used = 1 + header;
                    if (start + used > end) throw new ZstdException("truncated Huffman weights");
                    var fse = FseTable.Read(data, start + 1, start + 1 + header, 6, 255, out var tableBytes);
                    var bits = new BackwardBits(data, start + 1 + tableBytes, header - tableBytes);
                    var one = new FseState();
                    var two = new FseState();
                    one.Init(fse, bits);
                    two.Init(fse, bits);
                    count = 0;
                    while (true)
                    {
                        if (count >= 255) throw new ZstdException("too many Huffman weights");
                        weights[count++] = one.Symbol;
                        one.Update(bits);
                        if (bits.Remaining < 0)
                        {
                            if (count >= 255) throw new ZstdException("too many Huffman weights");
                            weights[count++] = two.Symbol;
                            break;
                        }
                        if (count >= 255) throw new ZstdException("too many Huffman weights");
                        weights[count++] = two.Symbol;
                        two.Update(bits);
                        if (bits.Remaining < 0)
                        {
                            if (count >= 255) throw new ZstdException("too many Huffman weights");
                            weights[count++] = one.Symbol;
                            break;
                        }
                    }
                }
                else
                {
                    count = header - 127;
                    used = 1 + (count + 1) / 2;
                    if (start + used > end) throw new ZstdException("truncated Huffman weights");
                    for (var i = 0; i < count; i++)
                    {
                        var b = data[start + 1 + i / 2];
                        weights[i] = (byte)(i % 2 == 0 ? b >> 4 : b & 15);
                    }
                }
                return FromWeights(weights, count);
            }

            static Huffman FromWeights(byte[] weights, int count)
            {
                long sum = 0;
                for (var i = 0; i < count; i++)
                {
                    if (weights[i] > 12) throw new ZstdException("bad Huffman weight");
                    if (weights[i] > 0) sum += 1L << (weights[i] - 1);
                }
                if (sum == 0) throw new ZstdException("bad Huffman weights");
                var maxBits = HighBit((uint)sum) + 1;
                var leftover = (1L << maxBits) - sum;
                if ((leftover & (leftover - 1)) != 0) throw new ZstdException("bad Huffman weights");
                weights[count] = (byte)(HighBit((uint)leftover) + 1);
                var symbols = count + 1;
                if (maxBits > 11) throw new ZstdException("Huffman code too long");
                var bits = new byte[symbols];
                for (var i = 0; i < symbols; i++) bits[i] = (byte)(weights[i] > 0 ? maxBits + 1 - weights[i] : 0);
                var size = 1 << maxBits;
                var table = new Huffman { MaxBits = maxBits, Symbols = new byte[size], Bits = new byte[size] };
                var rankCount = new int[maxBits + 2];
                for (var i = 0; i < symbols; i++) rankCount[bits[i]]++;
                var rankIndex = new int[maxBits + 2];
                rankIndex[maxBits] = 0;
                for (var i = maxBits; i >= 1; i--)
                {
                    rankIndex[i - 1] = rankIndex[i] + rankCount[i] * (1 << (maxBits - i));
                    for (var j = rankIndex[i]; j < rankIndex[i - 1]; j++) table.Bits[j] = (byte)i;
                }
                if (rankIndex[0] != size) throw new ZstdException("bad Huffman table");
                for (var i = 0; i < symbols; i++)
                {
                    if (bits[i] == 0) continue;
                    var code = rankIndex[bits[i]];
                    var length = 1 << (maxBits - bits[i]);
                    for (var j = 0; j < length; j++) table.Symbols[code + j] = (byte)i;
                    rankIndex[bits[i]] += length;
                }
                return table;
            }

            public void DecodeStream(byte[] data, int start, int length, byte[] output, int outStart, int outCount)
            {
                var bits = new BackwardBits(data, start, length);
                var mask = (1 << MaxBits) - 1;
                var state = (int)bits.Read(MaxBits);
                for (var i = 0; i < outCount; i++)
                {
                    output[outStart + i] = Symbols[state];
                    var count = Bits[state];
                    state = ((state << count) + (int)bits.Read(count)) & mask;
                }
                if (bits.Remaining != -MaxBits) throw new ZstdException("Huffman stream size mismatch");
            }
        }

        // ---- 系列の符号の表

        static readonly int[] LiteralBase =
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32, 40, 48, 64, 128, 256, 512,
            1024, 2048, 4096, 8192, 16384, 32768, 65536,
        };
        static readonly byte[] LiteralExtra =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
        };
        static readonly int[] MatchBase =
        {
            3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
            33, 34, 35, 37, 39, 41, 43, 47, 51, 59, 67, 83, 99, 131, 259, 515, 1027, 2051, 4099, 8195, 16387, 32771, 65539,
        };
        static readonly byte[] MatchExtra =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2,
            3, 3, 4, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
        };

        static readonly short[] LiteralDefault =
        {
            4, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 1, 1, 1, 1, 1, -1, -1, -1, -1,
        };
        static readonly short[] MatchDefault =
        {
            1, 4, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1, -1, -1,
        };
        static readonly short[] OffsetDefault =
        {
            1, 1, 1, 1, 1, 1, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1,
        };

        // ---- フレーム

        sealed class Frame
        {
            readonly byte[] input;
            int position;
            readonly Stream output;
            readonly Func<bool> cancelled;
            // 一致の参照先（ウィンドウ）。ブロックをまたいで前の出力を参照するので、出力を全部持つ。
            byte[] history = new byte[1 << 16];
            int length;
            readonly int[] repeats = { 1, 4, 8 };
            Huffman huffman;
            FseTable literalTable, offsetTable, matchTable;
            byte[] literals = new byte[1 << 17];

            public Frame(byte[] input, int position, Stream output, Func<bool> cancelled)
            {
                this.input = input;
                this.position = position;
                this.output = output;
                this.cancelled = cancelled;
            }

            byte Byte()
            {
                if (position >= input.Length) throw new ZstdException("truncated frame");
                return input[position++];
            }

            public int Decode()
            {
                var descriptor = Byte();
                var contentFlag = descriptor >> 6;
                var singleSegment = (descriptor & 0x20) != 0;
                var checksum = (descriptor & 0x04) != 0;
                var dictionaryFlag = descriptor & 3;
                if ((descriptor & 0x08) != 0) throw new ZstdException("reserved frame flag");
                if (!singleSegment) Byte();  // ウィンドウの大きさ（出力を全部持つので使わない）
                var dictionaryBytes = new[] { 0, 1, 2, 4 }[dictionaryFlag];
                uint dictionary = 0;
                for (var i = 0; i < dictionaryBytes; i++) dictionary |= (uint)Byte() << (8 * i);
                if (dictionary != 0) throw new ZstdException("zstd dictionaries are not supported");
                var contentBytes = contentFlag == 0 ? (singleSegment ? 1 : 0) : 1 << contentFlag;
                for (var i = 0; i < contentBytes; i++) Byte();
                while (true)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    var header = Byte() | (Byte() << 8) | (Byte() << 16);
                    var last = (header & 1) != 0;
                    var type = (header >> 1) & 3;
                    var size = header >> 3;
                    switch (type)
                    {
                        case 0:
                            if (position + size > input.Length) throw new ZstdException("truncated raw block");
                            Append(input, position, size);
                            position += size;
                            break;
                        case 1:
                            var value = Byte();
                            Reserve(size);
                            for (var i = 0; i < size; i++) history[length++] = value;
                            break;
                        case 2:
                            if (position + size > input.Length) throw new ZstdException("truncated block");
                            var before = length;
                            CompressedBlock(position, position + size);
                            position += size;
                            break;
                        default:
                            throw new ZstdException("reserved block type");
                    }
                    if (last) break;
                }
                if (checksum)
                {
                    if (position + 4 > input.Length) throw new ZstdException("truncated checksum");
                    position += 4;
                }
                output.Write(history, 0, length);
                return position;
            }

            void Reserve(int extra)
            {
                var need = (long)length + extra;
                if (need <= history.Length) return;
                if (need > int.MaxValue - 64) throw new ZstdException("output too large");
                var size = (long)history.Length;
                while (size < need) size *= 2;
                Array.Resize(ref history, (int)Math.Min(size, int.MaxValue - 64));
            }

            void Append(byte[] source, int start, int count)
            {
                Reserve(count);
                Buffer.BlockCopy(source, start, history, length, count);
                length += count;
            }

            void CompressedBlock(int start, int end)
            {
                var at = start;
                var literalCount = ReadLiterals(ref at, end);
                SequencesAndExecute(at, end, literalCount);
            }

            int ReadLiterals(ref int at, int end)
            {
                if (at >= end) throw new ZstdException("truncated literals");
                int b0 = input[at];
                var type = b0 & 3;
                var format = (b0 >> 2) & 3;
                if (type == 0 || type == 1)
                {
                    int size, headerBytes;
                    switch (format)
                    {
                        case 0:
                        case 2: size = b0 >> 3; headerBytes = 1; break;
                        case 1: size = (b0 >> 4) + (Byte(at + 1, end) << 4); headerBytes = 2; break;
                        default: size = (b0 >> 4) + (Byte(at + 1, end) << 4) + (Byte(at + 2, end) << 12); headerBytes = 3; break;
                    }
                    at += headerBytes;
                    EnsureLiterals(size);
                    if (type == 0)
                    {
                        if (at + size > end) throw new ZstdException("truncated raw literals");
                        Buffer.BlockCopy(input, at, literals, 0, size);
                        at += size;
                    }
                    else
                    {
                        var value = Byte(at, end);
                        for (var i = 0; i < size; i++) literals[i] = (byte)value;
                        at += 1;
                    }
                    return size;
                }
                int sizeBits, headBytes;
                var streams = format == 0 ? 1 : 4;
                switch (format)
                {
                    case 0:
                    case 1: sizeBits = 10; headBytes = 3; break;
                    case 2: sizeBits = 14; headBytes = 4; break;
                    default: sizeBits = 18; headBytes = 5; break;
                }
                long head = 0;
                for (var i = 0; i < headBytes; i++) head |= (long)Byte(at + i, end) << (8 * i);
                var mask = (1L << sizeBits) - 1;
                var regenerated = (int)((head >> 4) & mask);
                var compressed = (int)((head >> (4 + sizeBits)) & mask);
                at += headBytes;
                if (at + compressed > end) throw new ZstdException("truncated compressed literals");
                var streamStart = at;
                var streamEnd = at + compressed;
                if (type == 2)
                {
                    huffman = Huffman.Read(input, streamStart, streamEnd, out var used);
                    streamStart += used;
                }
                else if (huffman == null) throw new ZstdException("treeless literals without a previous table");
                EnsureLiterals(regenerated);
                if (streams == 1)
                {
                    huffman.DecodeStream(input, streamStart, streamEnd - streamStart, literals, 0, regenerated);
                }
                else
                {
                    if (streamEnd - streamStart < 6) throw new ZstdException("truncated jump table");
                    var s1 = input[streamStart] | (input[streamStart + 1] << 8);
                    var s2 = input[streamStart + 2] | (input[streamStart + 3] << 8);
                    var s3 = input[streamStart + 4] | (input[streamStart + 5] << 8);
                    var data = streamStart + 6;
                    var s4 = streamEnd - data - s1 - s2 - s3;
                    if (s4 <= 0) throw new ZstdException("bad jump table");
                    var segment = (regenerated + 3) / 4;
                    var lastSegment = regenerated - 3 * segment;
                    if (lastSegment < 0) throw new ZstdException("bad literal size");
                    huffman.DecodeStream(input, data, s1, literals, 0, segment);
                    huffman.DecodeStream(input, data + s1, s2, literals, segment, segment);
                    huffman.DecodeStream(input, data + s1 + s2, s3, literals, 2 * segment, segment);
                    huffman.DecodeStream(input, data + s1 + s2 + s3, s4, literals, 3 * segment, lastSegment);
                }
                at = streamEnd;
                return regenerated;
            }

            int Byte(int index, int end)
            {
                if (index >= end) throw new ZstdException("truncated block");
                return input[index];
            }

            void EnsureLiterals(int size)
            {
                if (size > literals.Length) literals = new byte[size];
            }

            FseTable Table(int mode, ref int at, int end, short[] defaults, int defaultLog, int maxLog, int maxSymbol,
                           FseTable previous)
            {
                switch (mode)
                {
                    case 0: return FseTable.FromCounts(defaults, defaults.Length, defaultLog);
                    case 1: return FseTable.Rle((byte)Byte(at++, end));
                    case 2:
                        var table = FseTable.Read(input, at, end, maxLog, maxSymbol, out var used);
                        at += used;
                        return table;
                    default:
                        return previous ?? throw new ZstdException("repeated table without a previous one");
                }
            }

            void SequencesAndExecute(int at, int end, int literalCount)
            {
                var b0 = Byte(at, end);
                int count;
                if (b0 == 0)
                {
                    count = 0;
                    at += 1;
                }
                else if (b0 < 128)
                {
                    count = b0;
                    at += 1;
                }
                else if (b0 < 255)
                {
                    count = ((b0 - 128) << 8) + Byte(at + 1, end);
                    at += 2;
                }
                else
                {
                    count = Byte(at + 1, end) + (Byte(at + 2, end) << 8) + 0x7F00;
                    at += 3;
                }
                var literalAt = 0;
                if (count > 0)
                {
                    var modes = Byte(at++, end);
                    if ((modes & 3) != 0) throw new ZstdException("reserved sequence mode bits");
                    literalTable = Table(modes >> 6, ref at, end, LiteralDefault, 6, 9, 35, literalTable);
                    offsetTable = Table((modes >> 4) & 3, ref at, end, OffsetDefault, 5, 8, 31, offsetTable);
                    matchTable = Table((modes >> 2) & 3, ref at, end, MatchDefault, 6, 9, 52, matchTable);
                    var bits = new BackwardBits(input, at, end - at);
                    var ll = new FseState();
                    var of = new FseState();
                    var ml = new FseState();
                    ll.Init(literalTable, bits);
                    of.Init(offsetTable, bits);
                    ml.Init(matchTable, bits);
                    for (var i = 0; i < count; i++)
                    {
                        var offsetCode = of.Symbol;
                        var matchCode = ml.Symbol;
                        var literalCode = ll.Symbol;
                        if (offsetCode > 31 || matchCode > 52 || literalCode > 35) throw new ZstdException("bad sequence code");
                        var offsetValue = (1L << offsetCode) + bits.Read(offsetCode);
                        var matchLength = MatchBase[matchCode] + (int)bits.Read(MatchExtra[matchCode]);
                        var literalLength = LiteralBase[literalCode] + (int)bits.Read(LiteralExtra[literalCode]);
                        if (i + 1 < count)
                        {
                            ll.Update(bits);
                            ml.Update(bits);
                            of.Update(bits);
                        }
                        var offset = Offset(offsetValue, literalLength);
                        if (literalAt + literalLength > literalCount) throw new ZstdException("literal length too large");
                        Append(literals, literalAt, literalLength);
                        literalAt += literalLength;
                        if (offset <= 0 || offset > length) throw new ZstdException("bad match offset");
                        Reserve(matchLength);
                        var from = length - (int)offset;
                        if (offset >= matchLength)
                        {
                            Buffer.BlockCopy(history, from, history, length, matchLength);
                            length += matchLength;
                        }
                        else
                        {
                            for (var j = 0; j < matchLength; j++) history[length++] = history[from + j];
                        }
                    }
                    if (bits.Remaining != 0) throw new ZstdException("sequence bitstream size mismatch");
                }
                Append(literals, literalAt, literalCount - literalAt);
            }

            long Offset(long value, int literalLength)
            {
                if (value > 3)
                {
                    var offset = value - 3;
                    repeats[2] = repeats[1];
                    repeats[1] = repeats[0];
                    repeats[0] = (int)offset;
                    return offset;
                }
                var index = (int)value - 1;
                if (literalLength == 0) index++;
                if (index == 0) return repeats[0];
                long chosen = index < 3 ? repeats[index] : repeats[0] - 1;
                if (index > 1) repeats[2] = repeats[1];
                repeats[1] = repeats[0];
                repeats[0] = (int)chosen;
                return chosen;
            }
        }
    }
}
