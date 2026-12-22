using System.Buffers.Binary;

namespace Nib;

/// <summary>
/// LZMA decoder for "alone" streams (13-byte header, then the range-coded data), the format of osu! replays.
/// A straight port of the reference decoder in the LZMA SDK (LzmaSpec.cpp, public domain) that decodes into one
/// growing buffer instead of a ring window: replays are a few hundred KB.
/// </summary>
public static class Lzma
{
    public static byte[] Decode(ReadOnlySpan<byte> data, int limit = 256 << 20)
    {
        if (data.Length < 13) throw new InvalidDataException("lzma: too short");
        int d = data[0];
        if (d >= 9 * 5 * 5) throw new InvalidDataException("lzma: bad properties");
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(data[5..]);
        bool known = size != ulong.MaxValue;
        if (limit < 1 || limit > 256 << 20 || data.Length > 256 << 20 || (known && size > (ulong)limit)) throw new InvalidDataException("lzma: too big");
        var dec = new Decoder(data[13..].ToArray(), d % 9, d / 9 % 5, d / 45, limit, Math.Max(4096u, BinaryPrimitives.ReadUInt32LittleEndian(data[1..])));
        return dec.Run(known, size);
    }

    private sealed class Decoder(byte[] src, int lc, int lp, int pb, int limit, uint dictionary)
    {
        private const int ModelBits = 11, MoveBits = 5, PosBitsMax = 4, States = 12, LenToPosStates = 4, AlignBits = 4;
        private const int EndPosModelIndex = 14, FullDistances = 1 << (EndPosModelIndex >> 1), MatchMinLen = 2;
        private const uint Top = 1u << 24;

        private int sp;
        private uint range = 0xFFFFFFFF, code;
        private byte[] dst = new byte[Math.Min(limit, 65536)];
        private int dp;

        private readonly ushort[] lit = Probs(0x300 << (lc + lp));
        private readonly ushort[] posSlot = Probs(LenToPosStates << 6);
        private readonly ushort[] align = Probs(1 << AlignBits);
        private readonly ushort[] posDec = Probs(1 + FullDistances - EndPosModelIndex);
        private readonly ushort[] isMatch = Probs(States << PosBitsMax);
        private readonly ushort[] isRep = Probs(States), isRepG0 = Probs(States), isRepG1 = Probs(States), isRepG2 = Probs(States);
        private readonly ushort[] isRep0Long = Probs(States << PosBitsMax);
        // length coders: choice, choice2, 16 low trees of 8, 16 mid trees of 8, one high tree of 256
        private readonly ushort[] lenProbs = Probs(2 + 128 + 128 + 256), repLenProbs = Probs(2 + 128 + 128 + 256);

        private static ushort[] Probs(int n)
        {
            var p = new ushort[n];
            Array.Fill(p, (ushort)(1 << (ModelBits - 1)));
            return p;
        }

        private uint Next() => sp < src.Length ? src[sp++] : throw new InvalidDataException("lzma: truncated");

        private int Bit(ushort[] p, int i)
        {
            uint v = p[i];
            uint bound = (range >> ModelBits) * v;
            int bit;
            if (code < bound)
            {
                v += ((1u << ModelBits) - v) >> MoveBits;
                range = bound;
                bit = 0;
            }
            else
            {
                v -= v >> MoveBits;
                code -= bound;
                range -= bound;
                bit = 1;
            }
            p[i] = (ushort)v;
            if (range < Top)
            {
                range <<= 8;
                code = (code << 8) | Next();
            }
            return bit;
        }

        private uint Direct(int n)
        {
            uint res = 0;
            do
            {
                range >>= 1;
                code -= range;
                uint t = 0u - (code >> 31);
                code += range & t;
                if (range < Top)
                {
                    range <<= 8;
                    code = (code << 8) | Next();
                }
                res = (res << 1) + t + 1;
            } while (--n > 0);
            return res;
        }

        private int Tree(ushort[] p, int b, int bits)
        {
            int m = 1;
            for (int i = 0; i < bits; i++) m = (m << 1) + Bit(p, b + m);
            return m - (1 << bits);
        }

        private int ReverseTree(ushort[] p, int b, int bits)
        {
            int m = 1, sym = 0;
            for (int i = 0; i < bits; i++)
            {
                int bit = Bit(p, b + m);
                m = (m << 1) + bit;
                sym |= bit << i;
            }
            return sym;
        }

        private int Len(ushort[] p, int posState)
        {
            if (Bit(p, 0) == 0) return Tree(p, 2 + (posState << 3), 3);
            if (Bit(p, 1) == 0) return 8 + Tree(p, 2 + 128 + (posState << 3), 3);
            return 16 + Tree(p, 2 + 256, 8);
        }

        private void Put(byte b)
        {
            if (dp >= limit) throw new InvalidDataException("lzma: too big");
            if (dp == dst.Length) Array.Resize(ref dst, Math.Min(limit, dst.Length * 2));
            dst[dp++] = b;
        }

        private void Literal(int state, uint rep0)
        {
            int prev = dp > 0 ? dst[dp - 1] : 0;
            int b = 0x300 * (((dp & ((1 << lp) - 1)) << lc) + (prev >> (8 - lc)));
            int sym = 1;
            if (state >= 7)
            {
                int match = dst[dp - (int)rep0 - 1];
                do
                {
                    int matchBit = (match >> 7) & 1;
                    match <<= 1;
                    int bit = Bit(lit, b + ((1 + matchBit) << 8) + sym);
                    sym = (sym << 1) | bit;
                    if (matchBit != bit) break;
                } while (sym < 0x100);
            }
            while (sym < 0x100) sym = (sym << 1) | Bit(lit, b + sym);
            Put((byte)(sym - 0x100));
        }

        private uint Distance(int len)
        {
            int slot = Tree(posSlot, Math.Min(len, LenToPosStates - 1) << 6, 6);
            if (slot < 4) return (uint)slot;
            int direct = (slot >> 1) - 1;
            uint dist = (uint)((2 | (slot & 1)) << direct);
            if (slot < EndPosModelIndex) return dist + (uint)ReverseTree(posDec, (int)dist - slot, direct);
            dist += Direct(direct - AlignBits) << AlignBits;
            return dist + (uint)ReverseTree(align, 0, AlignBits);
        }

        public byte[] Run(bool known, ulong size)
        {
            if (Next() != 0) throw new InvalidDataException("lzma: bad stream start");
            for (int i = 0; i < 4; i++) code = (code << 8) | Next();
            uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;
            int state = 0;
            ulong left = size;
            while (!known || left > 0)
            {
                int posState = dp & ((1 << pb) - 1);
                if (Bit(isMatch, (state << PosBitsMax) + posState) == 0)
                {
                    Literal(state, rep0);
                    state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                    left--;
                    continue;
                }
                int len;
                if (Bit(isRep, state) != 0)
                {
                    if (dp == 0) throw new InvalidDataException("lzma: bad repeat");
                    if (Bit(isRepG0, state) == 0)
                    {
                        if (Bit(isRep0Long, (state << PosBitsMax) + posState) == 0)
                        {
                            state = state < 7 ? 9 : 11;
                            Put(dst[dp - (int)rep0 - 1]);
                            left--;
                            continue;
                        }
                    }
                    else
                    {
                        uint dist;
                        if (Bit(isRepG1, state) == 0) dist = rep1;
                        else
                        {
                            if (Bit(isRepG2, state) == 0) dist = rep2;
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
                    len = Len(repLenProbs, posState);
                    state = state < 7 ? 8 : 11;
                }
                else
                {
                    rep3 = rep2;
                    rep2 = rep1;
                    rep1 = rep0;
                    len = Len(lenProbs, posState);
                    state = state < 7 ? 7 : 10;
                    rep0 = Distance(len);
                    if (rep0 == 0xFFFFFFFF) break;  // end marker
                    if (rep0 >= dictionary || rep0 >= (uint)dp) throw new InvalidDataException("lzma: bad distance");
                }
                len += MatchMinLen;
                if (known && (ulong)len > left) throw new InvalidDataException("lzma: data past the end");
                for (int i = 0; i < len; i++) Put(dst[dp - (int)rep0 - 1]);
                left -= (ulong)len;
            }
            if (known && left != 0) throw new InvalidDataException("lzma: early end");
            if (dp == dst.Length) return dst;
            return dst.AsSpan(0, dp).ToArray();
        }
    }
}
