#pragma once

#include <windows.h>
#include <cstring>

namespace er_iat
{
inline bool EqualsIgnoreCase(const char* a, const char* b)
{
    return a && b && _stricmp(a, b) == 0;
}

inline bool HookModuleImport(
    HMODULE module,
    const char* targetDllName,
    const char* targetFuncName,
    void* hookFn,
    void** originalFnOut)
{
    if (!module || !targetDllName || !targetFuncName || !hookFn)
        return false;

    auto* base = reinterpret_cast<const unsigned char*>(module);
    auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE)
        return false;

    auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE)
        return false;

    const IMAGE_DATA_DIRECTORY& importDir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (importDir.VirtualAddress == 0 || importDir.Size == 0)
        return false;

    auto* desc = reinterpret_cast<const IMAGE_IMPORT_DESCRIPTOR*>(base + importDir.VirtualAddress);
    for (; desc->Name != 0; ++desc)
    {
        const char* modName = reinterpret_cast<const char*>(base + desc->Name);
        if (!EqualsIgnoreCase(modName, targetDllName))
            continue;

        auto* origThunk = reinterpret_cast<const IMAGE_THUNK_DATA*>(
            base + (desc->OriginalFirstThunk ? desc->OriginalFirstThunk : desc->FirstThunk));
        auto* iatThunk = reinterpret_cast<IMAGE_THUNK_DATA*>(
            const_cast<unsigned char*>(base) + desc->FirstThunk);

        for (; origThunk->u1.AddressOfData != 0; ++origThunk, ++iatThunk)
        {
            if (IMAGE_SNAP_BY_ORDINAL(origThunk->u1.Ordinal))
                continue;

            auto* importByName = reinterpret_cast<const IMAGE_IMPORT_BY_NAME*>(base + origThunk->u1.AddressOfData);
            if (std::strcmp(reinterpret_cast<const char*>(importByName->Name), targetFuncName) != 0)
                continue;

            DWORD oldProtect = 0;
            if (!VirtualProtect(&iatThunk->u1.Function, sizeof(ULONG_PTR), PAGE_READWRITE, &oldProtect))
                return false;

            if (originalFnOut && *originalFnOut == nullptr)
                *originalFnOut = reinterpret_cast<void*>(iatThunk->u1.Function);

            iatThunk->u1.Function = reinterpret_cast<ULONG_PTR>(hookFn);
            VirtualProtect(&iatThunk->u1.Function, sizeof(ULONG_PTR), oldProtect, &oldProtect);
            FlushInstructionCache(GetCurrentProcess(), &iatThunk->u1.Function, sizeof(ULONG_PTR));
            return true;
        }
    }
    return false;
}
} // namespace er_iat
