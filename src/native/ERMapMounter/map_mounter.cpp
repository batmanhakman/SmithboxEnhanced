#include "map_mounter.hpp"
#include "dcx_zlib.hpp"
#include "iat_hook.hpp"
#include "rtti_scanner.hpp"

#include <windows.h>
#include <algorithm>
#include <cctype>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <set>
#include <sstream>
#include <unordered_map>

namespace fs = std::filesystem;

namespace er_mounter
{
namespace
{
std::mutex g_logMutex;
std::wstring g_logPath;
MounterConfig g_cfg;
std::vector<std::string> g_customMaps;
std::unordered_map<std::string, std::wstring> g_cacheRedirects; // lowercase suffix -> full cached path
std::unordered_map<std::string, std::wstring> g_modOverrides;   // lowercase relative path -> full path under modRoot
std::wstring g_fallbackGparamPath;

thread_local bool t_inHook = false;

using CreateFileW_t = HANDLE(WINAPI*)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
using GetFileAttributesW_t = DWORD(WINAPI*)(LPCWSTR);
using GetFileAttributesExW_t = BOOL(WINAPI*)(LPCWSTR, GET_FILEEX_INFO_LEVELS, LPVOID);

CreateFileW_t g_origCreateFileW = nullptr;
GetFileAttributesW_t g_origGetFileAttributesW = nullptr;
GetFileAttributesExW_t g_origGetFileAttributesExW = nullptr;

std::string ToLowerAscii(std::string s)
{
    for (char& c : s)
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    return s;
}

std::string Trim(const std::string& s)
{
    size_t a = 0;
    while (a < s.size() && (s[a] == ' ' || s[a] == '\t' || s[a] == '\r' || s[a] == '\n'))
        ++a;
    size_t b = s.size();
    while (b > a && (s[b - 1] == ' ' || s[b - 1] == '\t' || s[b - 1] == '\r' || s[b - 1] == '\n'))
        --b;
    return s.substr(a, b - a);
}

std::string WideToUtf8(const std::wstring& w)
{
    if (w.empty())
        return {};
    int len = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), nullptr, 0, nullptr, nullptr);
    std::string out(len, '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.c_str(), static_cast<int>(w.size()), out.data(), len, nullptr, nullptr);
    return out;
}

std::wstring Utf8ToWide(const std::string& s)
{
    if (s.empty())
        return {};
    int len = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), static_cast<int>(s.size()), nullptr, 0);
    std::wstring out(len, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.c_str(), static_cast<int>(s.size()), out.data(), len);
    return out;
}

void LogLine(const std::string& msg)
{
    if (g_logPath.empty())
        return;

    std::lock_guard<std::mutex> lock(g_logMutex);
    FILE* f = _wfopen(g_logPath.c_str(), L"ab");
    if (!f)
        return;
    std::fwrite(msg.data(), 1, msg.size(), f);
    std::fwrite("\r\n", 1, 2, f);
    std::fclose(f);
}

bool ReadFileBytes(const fs::path& p, std::vector<uint8_t>& out)
{
    std::ifstream ifs(p, std::ios::binary | std::ios::ate);
    if (!ifs)
        return false;
    auto sz = ifs.tellg();
    if (sz < 0)
        return false;
    out.resize(static_cast<size_t>(sz));
    ifs.seekg(0, std::ios::beg);
    if (sz > 0 && !ifs.read(reinterpret_cast<char*>(out.data()), sz))
        return false;
    return true;
}

bool WriteFileBytes(const fs::path& p, const std::vector<uint8_t>& bytes)
{
    std::error_code ec;
    fs::create_directories(p.parent_path(), ec);
    std::ofstream ofs(p, std::ios::binary | std::ios::trunc);
    if (!ofs)
        return false;
    if (!bytes.empty())
        ofs.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
    return ofs.good();
}

std::string NormalizeSlashesLower(const std::wstring& wpath)
{
    std::string u = ToLowerAscii(WideToUtf8(wpath));
    for (char& c : u)
    {
        if (c == '\\')
            c = '/';
    }
    return u;
}

bool EndsWith(const std::string& s, const std::string& suffix)
{
    return s.size() >= suffix.size() &&
           s.compare(s.size() - suffix.size(), suffix.size(), suffix) == 0;
}

std::wstring ResolveRedirectPath(LPCWSTR lpFileName, std::string& logAction)
{
    if (!lpFileName || !lpFileName[0])
        return {};

    std::string norm = NormalizeSlashesLower(lpFileName);

    // Do not intercept reads inside our own cache directory
    if (norm.find(".ermapmounter_cache") != std::string::npos)
        return {};

    // 1. Redirect worldmsblist* and *eventflagalloclist.dcx to merged cache files
    for (const auto& [suffix, target] : g_cacheRedirects)
    {
        if (EndsWith(norm, suffix))
        {
            logAction = "[REDIRECT-LIST] " + norm + " -> " + WideToUtf8(target);
            return target;
        }
    }

    // 2. Check custom map file hits / gparam fallback logging
    for (const auto& mapId : g_customMaps)
    {
        if (norm.find(mapId) == std::string::npos)
            continue;

        if (g_cfg.logAllMapLoads)
            logAction = "[MAP-ACCESS] " + norm;

        // Try direct relative match inside modRoot if caller probed an alternate path
        for (const auto& [rel, full] : g_modOverrides)
        {
            if (EndsWith(norm, rel))
                return {};
        }

        // If game probes a missing .gparam.dcx for this custom map, redirect to fallback gparam
        if (EndsWith(norm, ".gparam.dcx") && !g_fallbackGparamPath.empty())
        {
            std::error_code ec;
            if (!fs::exists(fs::path(lpFileName), ec))
            {
                logAction = "[GPARAM-FALLBACK] " + norm + " -> " + WideToUtf8(g_fallbackGparamPath);
                return g_fallbackGparamPath;
            }
        }
        break;
    }

    return {};
}

HANDLE WINAPI Hook_CreateFileW(
    LPCWSTR lpFileName,
    DWORD dwDesiredAccess,
    DWORD dwShareMode,
    LPSECURITY_ATTRIBUTES lpSecurityAttributes,
    DWORD dwCreationDisposition,
    DWORD dwFlagsAndAttributes,
    HANDLE hTemplateFile)
{
    if (t_inHook)
    {
        return g_origCreateFileW(lpFileName, dwDesiredAccess, dwShareMode, lpSecurityAttributes,
            dwCreationDisposition, dwFlagsAndAttributes, hTemplateFile);
    }

    t_inHook = true;
    std::string logAction;
    std::wstring redirected = ResolveRedirectPath(lpFileName, logAction);
    if (!logAction.empty())
        LogLine(logAction);

    HANDLE res = g_origCreateFileW(
        redirected.empty() ? lpFileName : redirected.c_str(),
        dwDesiredAccess, dwShareMode, lpSecurityAttributes,
        dwCreationDisposition, dwFlagsAndAttributes, hTemplateFile);
    t_inHook = false;
    return res;
}

DWORD WINAPI Hook_GetFileAttributesW(LPCWSTR lpFileName)
{
    if (t_inHook)
        return g_origGetFileAttributesW(lpFileName);

    t_inHook = true;
    std::string logAction;
    std::wstring redirected = ResolveRedirectPath(lpFileName, logAction);
    if (!logAction.empty())
        LogLine(logAction);

    DWORD res = g_origGetFileAttributesW(redirected.empty() ? lpFileName : redirected.c_str());
    t_inHook = false;
    return res;
}

BOOL WINAPI Hook_GetFileAttributesExW(
    LPCWSTR lpFileName,
    GET_FILEEX_INFO_LEVELS fInfoLevelId,
    LPVOID lpFileInformation)
{
    if (t_inHook)
        return g_origGetFileAttributesExW(lpFileName, fInfoLevelId, lpFileInformation);

    t_inHook = true;
    std::string logAction;
    std::wstring redirected = ResolveRedirectPath(lpFileName, logAction);
    if (!logAction.empty())
        LogLine(logAction);

    BOOL res = g_origGetFileAttributesExW(
        redirected.empty() ? lpFileName : redirected.c_str(),
        fInfoLevelId,
        lpFileInformation);
    t_inHook = false;
    return res;
}

std::vector<std::string> SplitCsvIds(const char* csv)
{
    std::vector<std::string> ids;
    if (!csv)
        return ids;
    std::stringstream ss(csv);
    std::string item;
    while (std::getline(ss, item, ','))
    {
        std::string norm = NormalizeMapId(item);
        if (IsValidMapId(norm))
            ids.push_back(norm);
    }
    return ids;
}

bool LooksLikeModRoot(const fs::path& dir)
{
    if (dir.empty())
        return false;
    std::error_code ec;
    return fs::exists(dir / L"map", ec) || fs::exists(dir / L"regulation.bin", ec);
}

void LoadIniConfig(const std::wstring& dllDir, MounterConfig& cfg)
{
    cfg.dllDir = dllDir;
    fs::path iniPath = fs::path(dllDir) / L"ERMapMounter.ini";
    std::wstring iniModRoot;
    bool forceModRoot = false;
    std::error_code ec;

    if (fs::exists(iniPath, ec))
    {
        wchar_t buf[2048]{};
        GetPrivateProfileStringW(L"Paths", L"ModRoot", L"", buf, 2048, iniPath.c_str());
        if (buf[0])
            iniModRoot = buf;

        GetPrivateProfileStringW(L"Maps", L"ExtraMaps", L"", buf, 2048, iniPath.c_str());
        if (buf[0])
            cfg.extraMaps = SplitCsvIds(WideToUtf8(buf).c_str());

        cfg.enableHooks = GetPrivateProfileIntW(L"Options", L"EnableHooks", 1, iniPath.c_str()) != 0;
        cfg.logAllMapLoads = GetPrivateProfileIntW(L"Options", L"LogAllMapLoads", 1, iniPath.c_str()) != 0;
        cfg.autoPatchInPlace = GetPrivateProfileIntW(L"Options", L"AutoPatchInPlace", 0, iniPath.c_str()) != 0;
        forceModRoot = GetPrivateProfileIntW(L"Options", L"ForceModRoot", 0, iniPath.c_str()) != 0;
    }

    if (!iniModRoot.empty())
    {
        fs::path p(iniModRoot);
        if (p.is_relative())
        {
            fs::path resolved = fs::weakly_canonical(fs::path(dllDir) / p, ec);
            cfg.modRoot = ec ? (fs::path(dllDir) / p).lexically_normal().wstring() : resolved.wstring();
        }
        else
        {
            cfg.modRoot = p.wstring();
        }
    }

    fs::path localParent = fs::path(dllDir).parent_path();
    if (!forceModRoot && LooksLikeModRoot(localParent))
    {
        fs::path canonLocal = fs::weakly_canonical(localParent, ec);
        if (ec)
            canonLocal = localParent.lexically_normal();

        std::error_code ecCfg;
        fs::path canonCfg = cfg.modRoot.empty() ? fs::path{} : fs::weakly_canonical(fs::path(cfg.modRoot), ecCfg);
        if (ecCfg && !cfg.modRoot.empty())
            canonCfg = fs::path(cfg.modRoot).lexically_normal();

        if (cfg.modRoot.empty() || !fs::exists(fs::path(cfg.modRoot), ecCfg) || canonCfg != canonLocal)
        {
            if (!cfg.modRoot.empty() && !iniModRoot.empty())
            {
                LogLine("[INFO] Using sibling ModRoot beside DLL (" + WideToUtf8(canonLocal.wstring()) +
                        ") instead of INI ModRoot (" + WideToUtf8(cfg.modRoot) + ")");
            }
            cfg.modRoot = canonLocal.wstring();
        }
    }

    if (cfg.modRoot.empty())
    {
        // Try parsing ModEngine2 config_eldenring.toml beside DLL, or <dllDir>\mod, or <dllDir> itself if it has a map folder
        fs::path toml = fs::path(dllDir) / L"config_eldenring.toml";
        if (fs::exists(toml, ec))
        {
            std::ifstream ifs(toml);
            std::string line;
            while (std::getline(ifs, line))
            {
                auto pos = line.find("path");
                if (pos == std::string::npos)
                    continue;
                auto q1 = line.find('"', pos);
                auto q2 = (q1 != std::string::npos) ? line.find('"', q1 + 1) : std::string::npos;
                if (q1 != std::string::npos && q2 != std::string::npos && q2 > q1 + 1)
                {
                    fs::path p = fs::path(Utf8ToWide(line.substr(q1 + 1, q2 - q1 - 1)));
                    if (p.is_relative())
                        p = fs::path(dllDir) / p;
                    if (fs::exists(p, ec))
                    {
                        cfg.modRoot = p.wstring();
                        break;
                    }
                }
            }
        }
    }

    if (cfg.modRoot.empty())
    {
        if (fs::exists(fs::path(dllDir) / L"mod", ec))
            cfg.modRoot = (fs::path(dllDir) / L"mod").wstring();
        else if (fs::exists(fs::path(dllDir) / L"map", ec))
            cfg.modRoot = dllDir;
    }
}
} // namespace

bool IsValidMapId(const std::string& id)
{
    if (id.size() != 12)
        return false;
    if (id[0] != 'm' || id[3] != '_' || id[6] != '_' || id[9] != '_')
        return false;
    constexpr int digitIdx[] = { 1, 2, 4, 5, 7, 8, 10, 11 };
    for (int idx : digitIdx)
    {
        if (!std::isdigit(static_cast<unsigned char>(id[idx])))
            return false;
    }
    return true;
}

std::string NormalizeMapId(std::string id)
{
    id = Trim(id);
    return ToLowerAscii(std::move(id));
}

bool IsOverworldMapId(const std::string& id)
{
    return id.size() >= 3 && (id.rfind("m60", 0) == 0 || id.rfind("m61", 0) == 0);
}

std::vector<std::string> ScanCustomMapIds(const std::wstring& modRoot, const std::vector<std::string>& extraMaps)
{
    std::set<std::string> unique;
    for (const auto& extra : extraMaps)
    {
        auto norm = NormalizeMapId(extra);
        if (IsValidMapId(norm))
            unique.insert(norm);
    }

    std::error_code ec;
    fs::path mapstudio = fs::path(modRoot) / L"map" / L"mapstudio";
    if (fs::exists(mapstudio, ec) && fs::is_directory(mapstudio, ec))
    {
        for (const auto& entry : fs::directory_iterator(mapstudio, ec))
        {
            if (!entry.is_regular_file(ec))
                continue;
            std::string fname = ToLowerAscii(WideToUtf8(entry.path().filename().wstring()));
            std::string stem;
            if (EndsWith(fname, ".msb.dcx"))
                stem = fname.substr(0, fname.size() - 8);
            else if (EndsWith(fname, ".msb"))
                stem = fname.substr(0, fname.size() - 4);
            else
                continue;

            if (IsValidMapId(stem))
                unique.insert(stem);
        }
    }

    return std::vector<std::string>(unique.begin(), unique.end());
}

bool MergeWorldLoadListBytes(
    const uint8_t* existingData,
    size_t existingSize,
    const std::vector<std::string>& mapIds,
    std::vector<uint8_t>& outDcx,
    std::string& err)
{
    std::vector<uint8_t> raw;
    if (existingData && existingSize > 0)
    {
        if (!er_dcx::DecompressDcx(existingData, existingSize, raw, err))
            return false;
    }

    std::string text(reinterpret_cast<const char*>(raw.data()), raw.size());
    std::string newline = (text.find("\r\n") != std::string::npos || text.empty()) ? "\r\n" : "\n";

    std::vector<std::string> lines;
    std::set<std::string> existingEntries;

    std::stringstream ss(text);
    std::string line;
    while (std::getline(ss, line))
    {
        if (!line.empty() && line.back() == '\r')
            line.pop_back();

        auto hashPos = line.find('#');
        std::string before = Trim(hashPos == std::string::npos ? line : line.substr(0, hashPos));
        constexpr const char* MapStudioLower = "map:/mapstudio/";
        constexpr const char* MapStudioCanon = "map:/MapStudio/";
        constexpr size_t PrefixLen = 15;
        if (!before.empty())
        {
            std::string lowerBefore = ToLowerAscii(before);
            if (lowerBefore.rfind(MapStudioLower, 0) == 0 && before.compare(0, PrefixLen, MapStudioCanon) != 0)
            {
                size_t firstNonWs = line.find_first_not_of(" \t");
                if (firstNonWs != std::string::npos && firstNonWs + PrefixLen <= line.size())
                    line.replace(firstNonWs, PrefixLen, MapStudioCanon);
                before.replace(0, PrefixLen, MapStudioCanon);
            }
            existingEntries.insert(ToLowerAscii(before));
        }

        lines.push_back(line);
    }

    for (const auto& mapId : mapIds)
    {
        std::string norm = NormalizeMapId(mapId);
        if (!IsValidMapId(norm))
            continue;
        std::string entry = "map:/MapStudio/" + norm + ".msb";
        std::string key = ToLowerAscii(entry);
        if (existingEntries.find(key) == existingEntries.end())
        {
            lines.push_back(entry);
            existingEntries.insert(key);
        }
    }

    std::string outText;
    for (const auto& l : lines)
    {
        outText += l;
        outText += newline;
    }

    outDcx = er_dcx::CompressDcxDflt10000_44_9(
        reinterpret_cast<const uint8_t*>(outText.data()),
        outText.size());
    return true;
}

bool MergeEventFlagAllocListBytes(
    const uint8_t* existingData,
    size_t existingSize,
    const std::vector<std::string>& mapIds,
    bool isOpenMap,
    std::vector<uint8_t>& outDcx,
    std::string& err)
{
    std::vector<uint8_t> raw;
    if (existingData && existingSize > 0)
    {
        if (!er_dcx::DecompressDcx(existingData, existingSize, raw, err))
            return false;
    }

    std::string text(reinterpret_cast<const char*>(raw.data()), raw.size());
    std::vector<std::string> lines;
    std::set<std::string> existingMaps;
    int maxIndex = 127;

    std::stringstream ss(text);
    std::string line;
    while (std::getline(ss, line))
    {
        std::string trimmed = Trim(line);
        if (trimmed.empty())
            continue;
        lines.push_back(trimmed);

        auto c1 = trimmed.find(',');
        if (c1 != std::string::npos)
        {
            try
            {
                int idx = std::stoi(trimmed.substr(0, c1));
                if (idx > maxIndex)
                    maxIndex = idx;
            }
            catch (...) {}

            auto c2 = trimmed.find(',', c1 + 1);
            std::string mapCol = Trim(c2 == std::string::npos
                ? trimmed.substr(c1 + 1)
                : trimmed.substr(c1 + 1, c2 - c1 - 1));
            existingMaps.insert(ToLowerAscii(mapCol));
        }
    }

    int nextIndex = maxIndex + 1;
    for (const auto& mapId : mapIds)
    {
        std::string norm = NormalizeMapId(mapId);
        if (!IsValidMapId(norm))
            continue;
        if (IsOverworldMapId(norm) != isOpenMap)
            continue;
        if (existingMaps.find(norm) != existingMaps.end())
            continue;
        if (nextIndex >= 400)
            break;

        lines.push_back(std::to_string(nextIndex) + "," + norm + ",0");
        existingMaps.insert(norm);
        ++nextIndex;
    }

    std::string outText;
    for (const auto& l : lines)
    {
        outText += l;
        outText += "\r\n";
    }

    outDcx = er_dcx::CompressDcxDflt10000_44_9(
        reinterpret_cast<const uint8_t*>(outText.data()),
        outText.size());
    return true;
}

bool SyncModDirectory(
    const std::wstring& modRoot,
    const std::vector<std::string>& extraMaps,
    int* outDiscoveredCount,
    std::string& logSummary)
{
    g_customMaps = ScanCustomMapIds(modRoot, extraMaps);
    if (outDiscoveredCount)
        *outDiscoveredCount = static_cast<int>(g_customMaps.size());

    g_cacheRedirects.clear();
    g_modOverrides.clear();
    g_fallbackGparamPath.clear();

    if (modRoot.empty())
    {
        logSummary = "ModRoot is empty.";
        return false;
    }

    fs::path root(modRoot);
    fs::path cacheRoot = root / L".ermapmounter_cache";

    // Index existing gparam fallback
    for (const wchar_t* gp : { L"param\\drawparam\\m60_00_0000.gparam.dcx", L"param\\drawparam\\default.gparam.dcx" })
    {
        fs::path cand = root / gp;
        std::error_code ec;
        if (fs::exists(cand, ec))
        {
            g_fallbackGparamPath = cand.wstring();
            break;
        }
    }

    if (g_customMaps.empty())
    {
        logSummary = "No custom mXX_XX_XX_XX maps discovered in ModRoot.";
        return true;
    }

    // Build merged worldloadlistlist.dcx caches
    static constexpr const wchar_t* LoadListFiles[] = {
        L"map\\worldmsblist.worldloadlistlist.dcx",
        L"map\\worldmsblist_dlc01.worldloadlistlist.dcx",
        L"map\\worldmsblist_dlc02.worldloadlistlist.dcx"
    };
    static constexpr const char* LoadListSuffixes[] = {
        "/map/worldmsblist.worldloadlistlist.dcx",
        "/map/worldmsblist_dlc01.worldloadlistlist.dcx",
        "/map/worldmsblist_dlc02.worldloadlistlist.dcx"
    };

    for (size_t i = 0; i < 3; ++i)
    {
        fs::path src = root / LoadListFiles[i];
        std::vector<uint8_t> existing;
        bool hasSrc = ReadFileBytes(src, existing);
        if (!hasSrc && i != 2)
            continue;

        std::vector<uint8_t> merged;
        std::string err;
        if (MergeWorldLoadListBytes(existing.data(), existing.size(), g_customMaps, merged, err))
        {
            fs::path dst = cacheRoot / LoadListFiles[i];
            if (WriteFileBytes(dst, merged))
                g_cacheRedirects[LoadListSuffixes[i]] = dst.wstring();
        }
        else
        {
            LogLine("[WARN] Failed merging " + std::string(LoadListSuffixes[i]) + ": " + err);
        }
    }

    // Build merged eventflagalloclist.dcx caches
    struct AllocTarget { const wchar_t* rel; const char* suffix; bool isOpen; };
    static constexpr AllocTarget AllocTargets[] = {
        { L"event\\eventflag\\legacymap_dlc02.eventflagalloclist.dcx", "/event/eventflag/legacymap_dlc02.eventflagalloclist.dcx", false },
        { L"event\\eventflag\\openmap_dlc02.eventflagalloclist.dcx",   "/event/eventflag/openmap_dlc02.eventflagalloclist.dcx",   true  }
    };

    for (const auto& t : AllocTargets)
    {
        bool anyMatching = std::any_of(g_customMaps.begin(), g_customMaps.end(),
            [&](const std::string& m) { return IsOverworldMapId(m) == t.isOpen; });
        if (!anyMatching)
            continue;

        fs::path src = root / t.rel;
        std::vector<uint8_t> existing;
        if (!ReadFileBytes(src, existing))
            continue;

        std::vector<uint8_t> merged;
        std::string err;
        if (MergeEventFlagAllocListBytes(existing.data(), existing.size(), g_customMaps, t.isOpen, merged, err))
        {
            fs::path dst = cacheRoot / t.rel;
            if (WriteFileBytes(dst, merged))
                g_cacheRedirects[t.suffix] = dst.wstring();
        }
    }

    std::ostringstream oss;
    oss << "Mounted " << g_customMaps.size() << " custom map(s): ";
    for (size_t i = 0; i < g_customMaps.size(); ++i)
    {
        if (i > 0) oss << ", ";
        oss << g_customMaps[i];
    }
    logSummary = oss.str();
    return true;
}

void InitializeRuntime(void* hModule)
{
    wchar_t modPath[MAX_PATH]{};
    GetModuleFileNameW(static_cast<HMODULE>(hModule), modPath, MAX_PATH);
    fs::path dllPath(modPath);
    std::wstring dllDir = dllPath.parent_path().wstring();
    g_logPath = (dllPath.parent_path() / L"ERMapMounter.log").wstring();

    LogLine("=== ERMapMounter.dll v1.0.0 Startup ===");
    LoadIniConfig(dllDir, g_cfg);
    LogLine("ModRoot: " + WideToUtf8(g_cfg.modRoot));

    int count = 0;
    std::string summary;
    SyncModDirectory(g_cfg.modRoot, g_cfg.extraMaps, &count, summary);
    LogLine(summary);

    if (g_cfg.enableHooks)
    {
        const wchar_t* hostModules[] = { nullptr, L"modengine2.dll", L"me3.dll" };
        for (const wchar_t* modName : hostModules)
        {
            HMODULE hm = GetModuleHandleW(modName);
            if (!hm)
                continue;

            bool h1 = er_iat::HookModuleImport(hm, "KERNEL32.dll", "CreateFileW",
                reinterpret_cast<void*>(&Hook_CreateFileW),
                reinterpret_cast<void**>(&g_origCreateFileW));
            bool h2 = er_iat::HookModuleImport(hm, "KERNEL32.dll", "GetFileAttributesW",
                reinterpret_cast<void*>(&Hook_GetFileAttributesW),
                reinterpret_cast<void**>(&g_origGetFileAttributesW));
            bool h3 = er_iat::HookModuleImport(hm, "KERNEL32.dll", "GetFileAttributesExW",
                reinterpret_cast<void*>(&Hook_GetFileAttributesExW),
                reinterpret_cast<void**>(&g_origGetFileAttributesExW));

            std::string modLabel = modName ? WideToUtf8(modName) : "eldenring.exe";
            LogLine("IAT Hooks on " + modLabel +
                ": CreateFileW=" + (h1 ? "OK" : "no") +
                ", GetFileAttributesW=" + (h2 ? "OK" : "no") +
                ", GetFileAttributesExW=" + (h3 ? "OK" : "no"));
        }
    }
}

void ShutdownRuntime()
{
    LogLine("=== ERMapMounter.dll Shutdown ===");
}

void RunRttiDiagnosticLog()
{
    auto hits = er_rtti::ScanProcessRttiDiagnostics();
    if (hits.empty())
    {
        LogLine("[RTTI] No CSWorld* RTTI symbols matched in host process.");
        return;
    }

    uintptr_t base = reinterpret_cast<uintptr_t>(GetModuleHandleW(nullptr));
    std::ostringstream oss;
    oss << "[RTTI] Host Base=0x" << std::hex << base << " | Matches=" << std::dec << hits.size();
    LogLine(oss.str());
    for (const auto& h : hits)
    {
        std::ostringstream line;
        line << "  " << h.symbol << " @ RVA 0x" << std::hex << h.rva;
        LogLine(line.str());
    }
}
} // namespace er_mounter

// ---- Exported C ABI for Smithbox / Automated Tests ------------------------------------------------------------------

extern "C" __declspec(dllexport) int ERMapMounter_GetVersion()
{
    return 100;
}

extern "C" __declspec(dllexport) int ERMapMounter_SyncDirectoryW(const wchar_t* modRoot, int* outDiscoveredCount)
{
    if (!modRoot)
        return 0;
    std::string summary;
    return er_mounter::SyncModDirectory(modRoot, {}, outDiscoveredCount, summary) ? 1 : 0;
}

extern "C" __declspec(dllexport) int ERMapMounter_MergeWorldLoadList(
    const uint8_t* inData,
    int inSize,
    const char* mapIdsCsv,
    uint8_t* outBuf,
    int outCapacity,
    int* outSize)
{
    if (!outSize)
        return 0;

    std::vector<std::string> ids;
    if (mapIdsCsv)
    {
        std::stringstream ss(mapIdsCsv);
        std::string item;
        while (std::getline(ss, item, ','))
        {
            auto norm = er_mounter::NormalizeMapId(item);
            if (er_mounter::IsValidMapId(norm))
                ids.push_back(norm);
        }
    }

    std::vector<uint8_t> merged;
    std::string err;
    if (!er_mounter::MergeWorldLoadListBytes(
            inData,
            inSize > 0 ? static_cast<size_t>(inSize) : 0,
            ids,
            merged,
            err))
    {
        return 0;
    }

    *outSize = static_cast<int>(merged.size());
    if (!outBuf || outCapacity < static_cast<int>(merged.size()))
        return 2; // Buffer too small; *outSize holds required size

    std::memcpy(outBuf, merged.data(), merged.size());
    return 1;
}

extern "C" __declspec(dllexport) int ERMapMounter_MergeEventFlagAllocList(
    const uint8_t* inData,
    int inSize,
    const char* mapIdsCsv,
    int isOpenMap,
    uint8_t* outBuf,
    int outCapacity,
    int* outSize)
{
    if (!outSize)
        return 0;

    std::vector<std::string> ids;
    if (mapIdsCsv)
    {
        std::stringstream ss(mapIdsCsv);
        std::string item;
        while (std::getline(ss, item, ','))
        {
            auto norm = er_mounter::NormalizeMapId(item);
            if (er_mounter::IsValidMapId(norm))
                ids.push_back(norm);
        }
    }

    std::vector<uint8_t> merged;
    std::string err;
    if (!er_mounter::MergeEventFlagAllocListBytes(
            inData,
            inSize > 0 ? static_cast<size_t>(inSize) : 0,
            ids,
            isOpenMap != 0,
            merged,
            err))
    {
        return 0;
    }

    *outSize = static_cast<int>(merged.size());
    if (!outBuf || outCapacity < static_cast<int>(merged.size()))
        return 2;

    std::memcpy(outBuf, merged.data(), merged.size());
    return 1;
}
