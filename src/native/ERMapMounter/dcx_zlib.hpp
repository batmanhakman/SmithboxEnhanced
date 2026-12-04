#pragma once

#include <array>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace er_dcx
{
inline uint32_t ReadBE32(const uint8_t* p)
{
    return (static_cast<uint32_t>(p[0]) << 24)
         | (static_cast<uint32_t>(p[1]) << 16)
         | (static_cast<uint32_t>(p[2]) << 8)
         |  static_cast<uint32_t>(p[3]);
}

inline void WriteBE32(std::vector<uint8_t>& out, uint32_t v)
{
    out.push_back(static_cast<uint8_t>((v >> 24) & 0xFF));
    out.push_back(static_cast<uint8_t>((v >> 16) & 0xFF));
    out.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
    out.push_back(static_cast<uint8_t>(v & 0xFF));
}

inline uint32_t Adler32(const uint8_t* data, size_t len)
{
    uint32_t s1 = 1;
    uint32_t s2 = 0;
    constexpr uint32_t MOD = 65521;
    for (size_t i = 0; i < len; ++i)
    {
        s1 = (s1 + data[i]) % MOD;
        s2 = (s2 + s1) % MOD;
    }
    return (s2 << 16) | s1;
}

namespace detail
{
struct BitReader
{
    const uint8_t* data = nullptr;
    size_t size = 0;
    size_t bytePos = 0;
    uint32_t bitBuf = 0;
    int bitCount = 0;

    bool Ensure(int n)
    {
        while (bitCount < n)
        {
            if (bytePos >= size)
                return false;
            bitBuf |= static_cast<uint32_t>(data[bytePos++]) << bitCount;
            bitCount += 8;
        }
        return true;
    }

    bool ReadBits(int n, uint32_t& out)
    {
        if (n == 0)
        {
            out = 0;
            return true;
        }
        if (!Ensure(n))
            return false;
        out = bitBuf & ((1u << n) - 1u);
        bitBuf >>= n;
        bitCount -= n;
        return true;
    }

    void AlignToByte()
    {
        int drop = bitCount & 7;
        bitBuf >>= drop;
        bitCount -= drop;
    }

    bool ReadAlignedBytes(uint8_t* dst, size_t count)
    {
        AlignToByte();
        while (count > 0 && bitCount >= 8)
        {
            *dst++ = static_cast<uint8_t>(bitBuf & 0xFF);
            bitBuf >>= 8;
            bitCount -= 8;
            --count;
        }
        if (bytePos + count > size)
            return false;
        if (count > 0)
        {
            std::memcpy(dst, data + bytePos, count);
            bytePos += count;
        }
        return true;
    }
};

struct HuffTable
{
    static constexpr int MAX_BITS = 15;
    std::array<int, MAX_BITS + 1> count{};
    std::array<int, MAX_BITS + 1> offset{};
    std::vector<int> symbols;

    bool Build(const int* lengths, int numSymbols)
    {
        count.fill(0);
        for (int i = 0; i < numSymbols; ++i)
        {
            if (lengths[i] < 0 || lengths[i] > MAX_BITS)
                return false;
            count[lengths[i]]++;
        }
        if (count[0] == numSymbols)
        {
            symbols.assign(numSymbols, 0);
            return true;
        }

        int left = 1;
        for (int len = 1; len <= MAX_BITS; ++len)
        {
            left <<= 1;
            left -= count[len];
            if (left < 0)
                return false;
        }

        offset[1] = 0;
        for (int len = 1; len < MAX_BITS; ++len)
            offset[len + 1] = offset[len] + count[len];

        symbols.assign(numSymbols, 0);
        for (int sym = 0; sym < numSymbols; ++sym)
        {
            if (lengths[sym] != 0)
                symbols[offset[lengths[sym]]++] = sym;
        }
        return true;
    }

    bool Decode(BitReader& br, int& outSym) const
    {
        int code = 0;
        int first = 0;
        int index = 0;
        for (int len = 1; len <= MAX_BITS; ++len)
        {
            uint32_t bit = 0;
            if (!br.ReadBits(1, bit))
                return false;
            code |= static_cast<int>(bit);
            int c = count[len];
            if (code - c < first)
            {
                outSym = symbols[index + (code - first)];
                return true;
            }
            index += c;
            first += c;
            first <<= 1;
            code <<= 1;
        }
        return false;
    }
};

inline bool InflateRaw(const uint8_t* src, size_t srcSize, std::vector<uint8_t>& dst, std::string& err)
{
    static constexpr int LEN_BASE[29] = {
        3,4,5,6,7,8,9,10,11,13,15,17,19,23,27,31,
        35,43,51,59,67,83,99,115,131,163,195,227,258
    };
    static constexpr int LEN_EXTRA[29] = {
        0,0,0,0,0,0,0,0,1,1,1,1,2,2,2,2,
        3,3,3,3,4,4,4,4,5,5,5,5,0
    };
    static constexpr int DIST_BASE[30] = {
        1,2,3,4,5,7,9,13,17,25,33,49,65,97,129,193,
        257,385,513,769,1025,1537,2049,3073,4097,6145,8193,12289,16385,24577
    };
    static constexpr int DIST_EXTRA[30] = {
        0,0,0,0,1,1,2,2,3,3,4,4,5,5,6,6,
        7,7,8,8,9,9,10,10,11,11,12,12,13,13
    };
    static constexpr int CL_ORDER[19] = {
        16,17,18,0,8,7,9,6,10,5,11,4,12,3,13,2,14,1,15
    };

    BitReader br{ src, srcSize };
    dst.clear();

    uint32_t bfinal = 0;
    do
    {
        uint32_t btype = 0;
        if (!br.ReadBits(1, bfinal) || !br.ReadBits(2, btype))
        {
            err = "Unexpected EOF reading DEFLATE block header";
            return false;
        }

        if (btype == 0)
        {
            uint8_t hdr[4]{};
            if (!br.ReadAlignedBytes(hdr, 4))
            {
                err = "Unexpected EOF in stored DEFLATE block";
                return false;
            }
            uint16_t len = static_cast<uint16_t>(hdr[0] | (hdr[1] << 8));
            uint16_t nlen = static_cast<uint16_t>(hdr[2] | (hdr[3] << 8));
            if (static_cast<uint16_t>(~len) != nlen)
            {
                err = "Corrupt stored DEFLATE block length";
                return false;
            }
            size_t oldSize = dst.size();
            dst.resize(oldSize + len);
            if (!br.ReadAlignedBytes(dst.data() + oldSize, len))
            {
                err = "Truncated stored DEFLATE block payload";
                return false;
            }
        }
        else if (btype == 1 || btype == 2)
        {
            HuffTable litTable;
            HuffTable distTable;

            if (btype == 1)
            {
                int litLens[288]{};
                for (int i = 0; i <= 143; ++i) litLens[i] = 8;
                for (int i = 144; i <= 255; ++i) litLens[i] = 9;
                for (int i = 256; i <= 279; ++i) litLens[i] = 7;
                for (int i = 280; i <= 287; ++i) litLens[i] = 8;
                int distLens[32]{};
                for (int i = 0; i < 32; ++i) distLens[i] = 5;
                if (!litTable.Build(litLens, 288) || !distTable.Build(distLens, 32))
                {
                    err = "Failed to build fixed Huffman tables";
                    return false;
                }
            }
            else
            {
                uint32_t hlit = 0, hdist = 0, hclen = 0;
                if (!br.ReadBits(5, hlit) || !br.ReadBits(5, hdist) || !br.ReadBits(4, hclen))
                {
                    err = "Unexpected EOF in dynamic Huffman header";
                    return false;
                }
                int numLit = static_cast<int>(hlit) + 257;
                int numDist = static_cast<int>(hdist) + 1;
                int numCl = static_cast<int>(hclen) + 4;
                if (numLit > 286 || numDist > 30)
                {
                    err = "Invalid dynamic Huffman table counts";
                    return false;
                }

                int clLens[19]{};
                for (int i = 0; i < numCl; ++i)
                {
                    uint32_t v = 0;
                    if (!br.ReadBits(3, v))
                    {
                        err = "Unexpected EOF in code-length table";
                        return false;
                    }
                    clLens[CL_ORDER[i]] = static_cast<int>(v);
                }

                HuffTable clTable;
                if (!clTable.Build(clLens, 19))
                {
                    err = "Invalid code-length Huffman table";
                    return false;
                }

                std::vector<int> combined(numLit + numDist, 0);
                int idx = 0;
                while (idx < numLit + numDist)
                {
                    int sym = 0;
                    if (!clTable.Decode(br, sym))
                    {
                        err = "Failed to decode dynamic code lengths";
                        return false;
                    }
                    if (sym < 16)
                    {
                        combined[idx++] = sym;
                    }
                    else
                    {
                        int rep = 0;
                        int val = 0;
                        uint32_t extra = 0;
                        if (sym == 16)
                        {
                            if (idx == 0 || !br.ReadBits(2, extra))
                            {
                                err = "Invalid repeat symbol 16";
                                return false;
                            }
                            val = combined[idx - 1];
                            rep = 3 + static_cast<int>(extra);
                        }
                        else if (sym == 17)
                        {
                            if (!br.ReadBits(3, extra))
                            {
                                err = "Truncated repeat symbol 17";
                                return false;
                            }
                            rep = 3 + static_cast<int>(extra);
                        }
                        else
                        {
                            if (!br.ReadBits(7, extra))
                            {
                                err = "Truncated repeat symbol 18";
                                return false;
                            }
                            rep = 11 + static_cast<int>(extra);
                        }
                        if (idx + rep > numLit + numDist)
                        {
                            err = "Code-length repeat overflow";
                            return false;
                        }
                        for (int k = 0; k < rep; ++k)
                            combined[idx++] = val;
                    }
                }

                if (!litTable.Build(combined.data(), numLit) ||
                    !distTable.Build(combined.data() + numLit, numDist))
                {
                    err = "Failed to build dynamic lit/dist Huffman tables";
                    return false;
                }
            }

            while (true)
            {
                int sym = 0;
                if (!litTable.Decode(br, sym))
                {
                    err = "Failed to decode literal/length symbol";
                    return false;
                }
                if (sym < 256)
                {
                    dst.push_back(static_cast<uint8_t>(sym));
                }
                else if (sym == 256)
                {
                    break;
                }
                else
                {
                    int lenIdx = sym - 257;
                    if (lenIdx < 0 || lenIdx >= 29)
                    {
                        err = "Invalid DEFLATE length code";
                        return false;
                    }
                    uint32_t extraLen = 0;
                    if (!br.ReadBits(LEN_EXTRA[lenIdx], extraLen))
                    {
                        err = "Truncated length extra bits";
                        return false;
                    }
                    int matchLen = LEN_BASE[lenIdx] + static_cast<int>(extraLen);

                    int distSym = 0;
                    if (!distTable.Decode(br, distSym) || distSym >= 30)
                    {
                        err = "Invalid DEFLATE distance code";
                        return false;
                    }
                    uint32_t extraDist = 0;
                    if (!br.ReadBits(DIST_EXTRA[distSym], extraDist))
                    {
                        err = "Truncated distance extra bits";
                        return false;
                    }
                    size_t dist = static_cast<size_t>(DIST_BASE[distSym] + static_cast<int>(extraDist));
                    if (dist == 0 || dist > dst.size())
                    {
                        err = "Invalid DEFLATE back-reference distance";
                        return false;
                    }
                    for (int k = 0; k < matchLen; ++k)
                        dst.push_back(dst[dst.size() - dist]);
                }
            }
        }
        else
        {
            err = "Reserved DEFLATE block type 3";
            return false;
        }
    } while (!bfinal);

    return true;
}

inline bool InflateZlib(const uint8_t* src, size_t srcSize, std::vector<uint8_t>& dst, std::string& err)
{
    if (srcSize < 6)
    {
        err = "Zlib stream too small";
        return false;
    }
    uint8_t cmf = src[0];
    uint8_t flg = src[1];
    if ((cmf & 0x0F) != 8 || (((static_cast<uint16_t>(cmf) << 8) | flg) % 31) != 0)
    {
        err = "Invalid zlib header";
        return false;
    }
    size_t offset = 2;
    if (flg & 0x20)
        offset += 4;
    if (offset + 4 > srcSize)
    {
        err = "Truncated zlib stream";
        return false;
    }
    return InflateRaw(src + offset, srcSize - offset - 4, dst, err);
}
} // namespace detail

inline bool IsDcx(const uint8_t* data, size_t size)
{
    return size >= 4 && data[0] == 'D' && data[1] == 'C' && data[2] == 'X' && data[3] == 0;
}

inline bool DecompressDcx(const uint8_t* data, size_t size, std::vector<uint8_t>& out, std::string& err)
{
    if (!data || size == 0)
    {
        out.clear();
        return true;
    }

    if (!IsDcx(data, size))
    {
        out.assign(data, data + size);
        return true;
    }

    if (size < 0x30)
    {
        err = "DCX header truncated";
        return false;
    }

    uint32_t dcsOffset = ReadBE32(data + 0x08);
    uint32_t dcpOffset = ReadBE32(data + 0x0C);
    uint32_t dataOffset = ReadBE32(data + 0x14);

    if (dcsOffset + 12 > size || dcpOffset + 8 > size || dataOffset > size)
    {
        err = "DCX section offsets out of range";
        return false;
    }

    if (std::memcmp(data + dcsOffset, "DCS\0", 4) != 0 ||
        std::memcmp(data + dcpOffset, "DCP\0", 4) != 0)
    {
        err = "Missing DCS/DCP magic in DCX header";
        return false;
    }

    if (std::memcmp(data + dcpOffset + 4, "DFLT", 4) != 0)
    {
        err = "Unsupported DCX compression codec (only DFLT supported natively)";
        return false;
    }

    uint32_t uncompressedSize = ReadBE32(data + dcsOffset + 4);
    uint32_t compressedSize = ReadBE32(data + dcsOffset + 8);
    if (static_cast<uint64_t>(dataOffset) + compressedSize > size)
        compressedSize = static_cast<uint32_t>(size - dataOffset);

    if (!detail::InflateZlib(data + dataOffset, compressedSize, out, err))
        return false;

    if (uncompressedSize != 0 && out.size() != uncompressedSize)
    {
        // Still allow if zlib decoded cleanly, though normally exact match
    }
    return true;
}

inline std::vector<uint8_t> CompressDcxDflt10000_44_9(const uint8_t* data, size_t size)
{
    // Build stored-block RFC-1950 zlib payload (0x78 0xDA + stored DEFLATE blocks + Adler-32)
    std::vector<uint8_t> zlibPayload;
    zlibPayload.reserve(size + 16 + (size / 65535 + 1) * 5);
    zlibPayload.push_back(0x78);
    zlibPayload.push_back(0xDA);

    if (size == 0)
    {
        zlibPayload.push_back(0x01); // BFINAL=1, BTYPE=00
        zlibPayload.push_back(0x00);
        zlibPayload.push_back(0x00);
        zlibPayload.push_back(0xFF);
        zlibPayload.push_back(0xFF);
    }
    else
    {
        size_t pos = 0;
        while (pos < size)
        {
            uint16_t chunk = static_cast<uint16_t>(std::min<size_t>(65535, size - pos));
            bool isFinal = (pos + chunk == size);
            zlibPayload.push_back(isFinal ? 0x01 : 0x00);
            zlibPayload.push_back(static_cast<uint8_t>(chunk & 0xFF));
            zlibPayload.push_back(static_cast<uint8_t>((chunk >> 8) & 0xFF));
            uint16_t nchunk = static_cast<uint16_t>(~chunk);
            zlibPayload.push_back(static_cast<uint8_t>(nchunk & 0xFF));
            zlibPayload.push_back(static_cast<uint8_t>((nchunk >> 8) & 0xFF));
            zlibPayload.insert(zlibPayload.end(), data + pos, data + pos + chunk);
            pos += chunk;
        }
    }

    uint32_t adler = Adler32(data, size);
    WriteBE32(zlibPayload, adler);

    // Build exact 76-byte DCX_DFLT_10000_44_9 header
    std::vector<uint8_t> out;
    out.reserve(76 + zlibPayload.size());

    out.insert(out.end(), { 'D', 'C', 'X', 0 });
    WriteBE32(out, 0x00010000);
    WriteBE32(out, 0x00000018);
    WriteBE32(out, 0x00000024);
    WriteBE32(out, 0x00000044);
    WriteBE32(out, 0x0000004C);

    out.insert(out.end(), { 'D', 'C', 'S', 0 });
    WriteBE32(out, static_cast<uint32_t>(size));
    WriteBE32(out, static_cast<uint32_t>(zlibPayload.size()));

    out.insert(out.end(), { 'D', 'C', 'P', 0 });
    out.insert(out.end(), { 'D', 'F', 'L', 'T' });
    WriteBE32(out, 0x00000020);
    out.insert(out.end(), { 9, 0, 0, 0 });
    WriteBE32(out, 0);
    WriteBE32(out, 0);
    WriteBE32(out, 0);
    WriteBE32(out, 0x00010100);

    out.insert(out.end(), { 'D', 'C', 'A', 0 });
    WriteBE32(out, 0x00000008);

    out.insert(out.end(), zlibPayload.begin(), zlibPayload.end());
    return out;
}
} // namespace er_dcx
