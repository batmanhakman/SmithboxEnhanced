#include "map_mounter.hpp"
#include <windows.h>
#include <cwctype>
#include <string>

namespace
{
bool g_runtimeActive = false;

bool IsGameHostProcess()
{
    wchar_t forceBuf[8]{};
    if (GetEnvironmentVariableW(L"ER_MAPMOUNTER_FORCE_RUNTIME", forceBuf, 8) > 0 && forceBuf[0] == L'1')
        return true;

    wchar_t exePath[MAX_PATH]{};
    DWORD len = GetModuleFileNameW(nullptr, exePath, MAX_PATH);
    if (len == 0 || len >= MAX_PATH)
        return false;

    std::wstring path(exePath, len);
    size_t slash = path.find_last_of(L"\\/");
    std::wstring name = (slash == std::wstring::npos) ? path : path.substr(slash + 1);
    for (wchar_t& ch : name)
        ch = static_cast<wchar_t>(std::towlower(ch));

    return name == L"eldenring.exe" || name == L"start_protected_game.exe";
}

DWORD WINAPI RttiWorkerProc(LPVOID)
{
    Sleep(1500);
    er_mounter::RunRttiDiagnosticLog();
    return 0;
}
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ulReasonForCall, LPVOID)
{
    switch (ulReasonForCall)
    {
    case DLL_PROCESS_ATTACH:
        DisableThreadLibraryCalls(hModule);
        if (IsGameHostProcess())
        {
            g_runtimeActive = true;
            er_mounter::InitializeRuntime(hModule);
            if (HANDLE hThread = CreateThread(nullptr, 0, RttiWorkerProc, nullptr, 0, nullptr))
                CloseHandle(hThread);
        }
        break;

    case DLL_PROCESS_DETACH:
        if (g_runtimeActive)
        {
            er_mounter::ShutdownRuntime();
            g_runtimeActive = false;
        }
        break;
    }
    return TRUE;
}
