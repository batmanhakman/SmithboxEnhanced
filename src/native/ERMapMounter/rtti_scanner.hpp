#pragma once

#include <windows.h>
#include <cstdint>
#include <cstring>
#include <string>
#include <vector>

namespace er_rtti
{
struct RttiHit
{
    std::string symbol;
    uintptr_t rva = 0;
};

inline std::vector<RttiHit> ScanProcessRttiDiagnostics()
{
    std::vector<RttiHit> hits;
    HMODULE exe = GetModuleHandleW(nullptr);
    if (!exe)
        return hits;

    auto* base = reinterpret_cast<const uint8_t*>(exe);
    auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE)
        return hits;

    auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE)
        return hits;

    static constexpr const char* Targets[] = {
        ".?AVCSWorldInfoOwner@CS@@",
        ".?AVCSWorldAreaInfo@CS@@",
        ".?AVCSWorldBlockInfo@CS@@",
        ".?AVCSEventFlagManImp@CS@@",
        ".?AVCSFieldArea@CS@@",
        ".?AVWorldChrMan@CS@@"
    };

    const IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);
    for (WORD i = 0; i < nt->FileHeader.NumberOfSections; ++i, ++sec)
    {
        // Only scan readable data sections (.data, .rdata), never write or touch code
        if ((sec->Characteristics & IMAGE_SCN_MEM_READ) == 0 ||
            (sec->Characteristics & IMAGE_SCN_MEM_EXECUTE) != 0)
        {
            continue;
        }

        const uint8_t* start = base + sec->VirtualAddress;
        size_t len = sec->Misc.VirtualSize;
        if (len < 16)
            continue;

        for (const char* target : Targets)
        {
            size_t tlen = std::strlen(target);
            if (len < tlen)
                continue;

            for (size_t off = 0; off + tlen <= len; ++off)
            {
                if (start[off] == '.' && std::memcmp(start + off, target, tlen) == 0)
                {
                    uintptr_t rva = static_cast<uintptr_t>((start + off) - base);
                    hits.push_back({ target, rva });
                    break;
                }
            }
        }
    }

    return hits;
}
} // namespace er_rtti
