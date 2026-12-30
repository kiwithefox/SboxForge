using System.Buffers.Binary;
using System.Text;

namespace SboxForge.Source1.Bsp;

/// <summary>
/// Managed LZMA decoder for Valve BSP lumps. Valve stores a 17 byte header
/// ('LZMA', actualSize, lzmaSize, properties[5]) followed by a raw LZMA range-coded stream.
/// </summary>
public static class LzmaDecoder
{
    public const uint ValveLzmaId = 0x414D5A4C; // "LZMA"

    public static bool IsValveLzmaLump(ReadOnlySpan<byte> lumpData) =>
        lumpData.Length >= 17 && BinaryPrimitives.ReadUInt32LittleEndian(lumpData) == ValveLzmaId;

    public static int ValveActualSize(ReadOnlySpan<byte> lumpData)
    {
        if (!IsValveLzmaLump(lumpData)) return lumpData.Length;
        return (int)BinaryPrimitives.ReadUInt32LittleEndian(lumpData.Slice(4, 4));
    }

    /// <summary>Decompresses a Valve LZMA lump, or returns a copy unchanged when it is not compressed.</summary>
    public static byte[] DecompressLump(ReadOnlySpan<byte> lumpData, int maxOutputSize = 512 * 1024 * 1024)
    {
        if (!IsValveLzmaLump(lumpData)) return lumpData.ToArray();
        uint actualSize = BinaryPrimitives.ReadUInt32LittleEndian(lumpData.Slice(4, 4));
        uint lzmaSize = BinaryPrimitives.ReadUInt32LittleEndian(lumpData.Slice(8, 4));
        if (actualSize > (uint)maxOutputSize) throw new InvalidDataException($"LZMA lump is too large ({actualSize} bytes).");
        if (17L + lzmaSize > lumpData.Length)
            throw new InvalidDataException($"LZMA lump header is truncated: lzmaSize={lzmaSize}, lump length={lumpData.Length}.");
        byte[] props = lumpData.Slice(12, 5).ToArray();
        return DecompressRaw(props, actualSize, lumpData.Slice(17, (int)lzmaSize));
    }

    /// <summary>Decompresses a standard 13-byte .lzma "alone" stream (5 properties bytes + 8 size bytes + data).</summary>
    public static byte[] DecompressAlone(ReadOnlySpan<byte> stream, int maxOutputSize = 512 * 1024 * 1024)
    {
        if (stream.Length < 18) throw new InvalidDataException("LZMA stream is too short.");
        byte[] props = stream.Slice(0, 5).ToArray();
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(stream.Slice(5, 8));
        if (size == ulong.MaxValue) throw new NotSupportedException("LZMA streams with an unknown output size are not supported.");
        if (size > (ulong)maxOutputSize) throw new InvalidDataException("LZMA stream is too large.");
        return DecompressRaw(props, size, stream.Slice(13));
    }

    public static byte[] DecompressRaw(byte[] props5, ulong outputSize, ReadOnlySpan<byte> compressed, int maxOutputSize = 512 * 1024 * 1024)
    {
        if (props5.Length < 5) throw new InvalidDataException("LZMA properties must be 5 bytes.");
        if (outputSize > (ulong)maxOutputSize) throw new InvalidDataException($"LZMA output is too large ({outputSize} bytes).");
        byte d = props5[0];
        if (d >= 9 * 5 * 5) throw new InvalidDataException($"Invalid LZMA properties byte 0x{d:X2}.");
        int lc = d % 9;
        d /= 9;
        int lp = d % 5;
        int pb = d / 5;
        if (lc > 8 || lp > 4 || pb > 4) throw new InvalidDataException("Invalid LZMA lc/lp/pb properties.");
        int dictSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(props5.AsSpan(1, 4));
        var decoder = new Decoder(lc, lp, pb, dictSize, compressed.ToArray());
        return decoder.Decode(outputSize);
    }

    private sealed class RangeDecoder
    {
        private readonly byte[] _data;
        private int _pos;
        private uint _range;
        private uint _code;
        private const uint TopValue = 1u << 24;

        public RangeDecoder(byte[] data)
        {
            _data = data;
            if (data.Length < 5) throw new InvalidDataException("LZMA range-coded stream is truncated.");
            if (data[0] != 0) throw new InvalidDataException("Invalid LZMA range coder initial byte.");
            _pos = 1;
            _range = 0xFFFFFFFF;
            _code = ((uint)ReadByte() << 24) | ((uint)ReadByte() << 16) | ((uint)ReadByte() << 8) | ReadByte();
        }

        private byte ReadByte()
        {
            if (_pos < _data.Length) return _data[_pos++];
            _pos++;
            return 0;
        }

        private void Normalize()
        {
            if (_range < TopValue)
            {
                _range <<= 8;
                _code = (_code << 8) | ReadByte();
            }
        }

        public int DecodeBit(ushort[] probs, int index)
        {
            Normalize();
            uint prob = probs[index];
            uint bound = (_range >> 11) * prob;
            if (_code < bound)
            {
                _range = bound;
                probs[index] = (ushort)(prob + ((2048 - prob) >> 5));
                return 0;
            }
            _range -= bound;
            _code -= bound;
            probs[index] = (ushort)(prob - (prob >> 5));
            return 1;
        }

        public int BitTree(ushort[] probs, int offset, int numBits)
        {
            int m = 1;
            for (int i = 0; i < numBits; i++) m = (m << 1) | DecodeBit(probs, offset + m);
            return m - (1 << numBits);
        }

        public int BitTreeReverse(ushort[] probs, int offset, int numBits)
        {
            int m = 1, symbol = 0;
            for (int i = 0; i < numBits; i++)
            {
                int bit = DecodeBit(probs, offset + m);
                m = (m << 1) | bit;
                symbol |= bit << i;
            }
            return symbol;
        }

        public uint DecodeDirectBits(int numBits)
        {
            uint result = 0;
            for (int i = 0; i < numBits; i++)
            {
                Normalize();
                _range >>= 1;
                if (_code >= _range)
                {
                    _code -= _range;
                    result = (result << 1) | 1;
                }
                else result <<= 1;
            }
            return result;
        }
    }

    private sealed class LengthDecoder
    {
        private readonly ushort[] _choice = new ushort[2];
        private readonly ushort[] _low = new ushort[16 * 8];
        private readonly ushort[] _mid = new ushort[16 * 8];
        private readonly ushort[] _high = new ushort[256];

        public LengthDecoder()
        {
            Array.Fill(_choice, (ushort)1024);
            Array.Fill(_low, (ushort)1024);
            Array.Fill(_mid, (ushort)1024);
            Array.Fill(_high, (ushort)1024);
        }

        public int Decode(RangeDecoder rc, int posState)
        {
            if (rc.DecodeBit(_choice, 0) == 0) return rc.BitTree(_low, posState * 8, 3);
            if (rc.DecodeBit(_choice, 1) == 0) return 8 + rc.BitTree(_mid, posState * 8, 3);
            return 16 + rc.BitTree(_high, 0, 8);
        }
    }

    private sealed class Decoder
    {
        private readonly int _lc, _lp, _pb;
        private readonly int _posStates, _lpMask, _pbMask, _dictSize;
        private readonly RangeDecoder _rc;
        private readonly ushort[] _isMatch;
        private readonly ushort[] _isRep = new ushort[12];
        private readonly ushort[] _isRepG0 = new ushort[12];
        private readonly ushort[] _isRepG1 = new ushort[12];
        private readonly ushort[] _isRepG2 = new ushort[12];
        private readonly ushort[] _isRep0Long;
        private readonly ushort[] _posSlot = new ushort[4 * 64];
        private readonly ushort[] _posSpecial = new ushort[114];
        private readonly ushort[] _align = new ushort[16];
        private readonly ushort[] _literal;
        private readonly LengthDecoder _lenDecoder = new();
        private readonly LengthDecoder _repLenDecoder = new();

        public Decoder(int lc, int lp, int pb, int dictSize, byte[] data)
        {
            _lc = lc; _lp = lp; _pb = pb; _dictSize = dictSize;
            _posStates = 1 << pb;
            _lpMask = (1 << lp) - 1;
            _pbMask = (1 << pb) - 1;
            _rc = new RangeDecoder(data);
            _isMatch = new ushort[12 * _posStates];
            _isRep0Long = new ushort[12 * _posStates];
            _literal = new ushort[0x300 << (lc + lp)];
            Array.Fill(_isMatch, (ushort)1024);
            Array.Fill(_isRep, (ushort)1024);
            Array.Fill(_isRepG0, (ushort)1024);
            Array.Fill(_isRepG1, (ushort)1024);
            Array.Fill(_isRepG2, (ushort)1024);
            Array.Fill(_isRep0Long, (ushort)1024);
            Array.Fill(_posSlot, (ushort)1024);
            Array.Fill(_posSpecial, (ushort)1024);
            Array.Fill(_align, (ushort)1024);
            Array.Fill(_literal, (ushort)1024);
        }

        private static int StateUpdateChar(int s) => s < 4 ? 0 : (s < 10 ? s - 3 : s - 6);
        private static int StateUpdateMatch(int s) => s < 7 ? 7 : 10;
        private static int StateUpdateRep(int s) => s < 7 ? 8 : 11;
        private static int StateUpdateShortRep(int s) => s < 7 ? 9 : 11;
        private static int LenToPosState(int len) => System.Math.Min(len - 2, 3);

        public byte[] Decode(ulong outputSize)
        {
            byte[] output = new byte[(int)outputSize];
            int outPos = 0;
            int state = 0;
            uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;
            byte prevByte = 0;
            uint pos = 0;
            while (pos < outputSize)
            {
                int posState = (int)(pos & (uint)_pbMask);
                if (_rc.DecodeBit(_isMatch, state * _posStates + posState) == 0)
                {
                    // Literal.
                    int litState = (int)(((pos & (uint)_lpMask) << _lc) + (uint)(prevByte >> (8 - _lc)));
                    int off = litState * 0x300;
                    int symbol = 1;
                    if (state >= 7)
                    {
                        uint matchPos = pos - rep0 - 1;
                        if (matchPos >= pos || matchPos >= outputSize) throw new InvalidDataException("LZMA literal match distance is out of range.");
                        int matchByte = output[(int)matchPos];
                        do
                        {
                            int matchBit = (matchByte >> 7) & 1;
                            matchByte <<= 1;
                            int bit = _rc.DecodeBit(_literal, off + ((1 + matchBit) << 8) + symbol);
                            symbol = (symbol << 1) | bit;
                            if (matchBit != bit)
                            {
                                while (symbol < 0x100) symbol = (symbol << 1) | _rc.DecodeBit(_literal, off + symbol);
                                break;
                            }
                        } while (symbol < 0x100);
                    }
                    else
                    {
                        while (symbol < 0x100) symbol = (symbol << 1) | _rc.DecodeBit(_literal, off + symbol);
                    }
                    byte b = (byte)(symbol - 0x100);
                    output[outPos++] = b;
                    pos++;
                    prevByte = b;
                    state = StateUpdateChar(state);
                    continue;
                }

                int len;
                if (_rc.DecodeBit(_isRep, state) == 0)
                {
                    // Simple match: move rep distances and decode a new distance.
                    rep3 = rep2; rep2 = rep1; rep1 = rep0;
                    len = _lenDecoder.Decode(_rc, posState) + 2;
                    state = StateUpdateMatch(state);
                    int slot = _rc.BitTree(_posSlot, LenToPosState(len) * 64, 6);
                    if (slot < 4) rep0 = (uint)slot;
                    else
                    {
                        int numDirectBits = (slot >> 1) - 1;
                        rep0 = (uint)((2 | (slot & 1)) << numDirectBits);
                        if (slot < 14)
                        {
                            rep0 += (uint)_rc.BitTreeReverse(_posSpecial, (int)rep0 - slot - 1, numDirectBits);
                        }
                        else
                        {
                            rep0 += _rc.DecodeDirectBits(numDirectBits - 4) << 4;
                            rep0 += (uint)_rc.BitTreeReverse(_align, 0, 4);
                            if (rep0 == 0xFFFFFFFF)
                            {
                                if (pos == outputSize) break;
                                throw new InvalidDataException("Unexpected LZMA end marker before the declared output size.");
                            }
                        }
                    }
                }
                else
                {
                    if (_rc.DecodeBit(_isRepG0, state) == 0)
                    {
                        if (_rc.DecodeBit(_isRep0Long, state * _posStates + posState) == 0)
                        {
                            // Short rep: one byte at rep0.
                            state = StateUpdateShortRep(state);
                            if (rep0 + 1 > pos) throw new InvalidDataException("LZMA short rep distance is out of range.");
                            byte sb = output[(int)(pos - rep0 - 1)];
                            output[outPos++] = sb;
                            pos++;
                            prevByte = sb;
                            continue;
                        }
                    }
                    else
                    {
                        uint dist;
                        if (_rc.DecodeBit(_isRepG1, state) == 0) dist = rep1;
                        else
                        {
                            if (_rc.DecodeBit(_isRepG2, state) == 0) dist = rep2;
                            else
                            {
                                dist = rep3;
                                rep3 = rep2;
                            }
                            rep2 = rep1;
                        }
                        rep1 = rep0;
                        rep0 = dist;
                    }
                    len = _repLenDecoder.Decode(_rc, posState) + 2;
                    state = StateUpdateRep(state);
                }

                if (rep0 + 1 > pos) throw new InvalidDataException($"LZMA match distance {rep0} exceeds output position {pos}.");
                if (rep0 >= (uint)System.Math.Max(1, _dictSize) && _dictSize > 0 && rep0 >= 0x80000000) throw new InvalidDataException("LZMA distance exceeds dictionary size.");
                for (int i = 0; i < len && pos < outputSize; i++)
                {
                    byte b = output[(int)(pos - rep0 - 1)];
                    output[outPos++] = b;
                    pos++;
                    prevByte = b;
                }
                if (outPos > output.Length) throw new InvalidDataException("LZMA stream produced more bytes than declared.");
            }
            return output;
        }
    }
}
