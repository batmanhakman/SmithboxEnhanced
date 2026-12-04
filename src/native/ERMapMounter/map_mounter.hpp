#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace er_mounter
{
struct MounterConfig
{
    std::wstring modRoot;
    std::wstring dllDir;
    std::vector<std::string> extraMaps;
    bool enableHooks = true;
    bool logAllMapLoads = true;
    bool autoPatchInPlace = false;
};

bool IsValidMapId(const std::string& id);
std::string NormalizeMapId(std::string id);
bool IsOverworldMapId(const std::string& id);

std::vector<std::string> ScanCustomMapIds(const std::wstring& modRoot, const std::vector<std::string>& extraMaps);

bool MergeWorldLoadListBytes(
    const uint8_t* existingData,
    size_t existingSize,
    const std::vector<std::string>& mapIds,
    std::vector<uint8_t>& outDcx,
    std::string& err);

bool MergeEventFlagAllocListBytes(
    const uint8_t* existingData,
    size_t existingSize,
    const std::vector<std::string>& mapIds,
    bool isOpenMap,
    std::vector<uint8_t>& outDcx,
    std::string& err);

bool SyncModDirectory(
    const std::wstring& modRoot,
    const std::vector<std::string>& extraMaps,
    int* outDiscoveredCount,
    std::string& logSummary);

void InitializeRuntime(void* hModule);
void ShutdownRuntime();
void RunRttiDiagnosticLog();
} // namespace er_mounter
