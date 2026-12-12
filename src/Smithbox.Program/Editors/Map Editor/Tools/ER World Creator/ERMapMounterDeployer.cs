using StudioCore.Application;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>
/// Result returned when deploying ERMapMounter.dll and ERMapMounter.ini into a mod project.
/// </summary>
public sealed class ERMapMounterDeployResult
{
    public bool Success { get; init; }
    public string DllPath { get; init; } = string.Empty;
    public string IniPath { get; init; } = string.Empty;
    public string ModEngine2Snippet { get; init; } = string.Empty;
    public IReadOnlyList<string> DiscoveredMaps { get; init; } = Array.Empty<string>();
    public string Message { get; init; } = string.Empty;
    public string? Error { get; init; }
}

/// <summary>
/// Packages and deploys the native <c>ERMapMounter.dll</c> alongside a generated
/// <c>ERMapMounter.ini</c> into a mod project directory for ModEngine2 / ModEngine3 use.
/// </summary>
public static class ERMapMounterDeployer
{
    public const string DllFileName = "ERMapMounter.dll";
    public const string IniFileName = "ERMapMounter.ini";
    public const string DeploySubfolder = "ERMapMounter";

    /// <summary>
    /// Locates the compiled Win64 <c>ERMapMounter.dll</c> shipped with Smithbox or in the repo build tree.
    /// </summary>
    public static string? FindCompiledDllPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var directCandidates = new[]
        {
            Path.Combine(baseDir, "native", "win-x64", DllFileName),
            Path.Combine(baseDir, DllFileName)
        };

        foreach (var candidate in directCandidates)
        {
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }

        // Walk ancestor directories (supports running from bin/ or test hosts inside the source repo).
        var dir = new DirectoryInfo(baseDir);
        for (int depth = 0; depth < 10 && dir != null; depth++, dir = dir.Parent)
        {
            var repoNative = Path.Combine(dir.FullName, "src", "native", "win-x64", DllFileName);
            if (File.Exists(repoNative))
                return Path.GetFullPath(repoNative);

            var cmakeRelease = Path.Combine(dir.FullName, "src", "native", "ERMapMounter", "build", "Release", DllFileName);
            if (File.Exists(cmakeRelease))
                return Path.GetFullPath(cmakeRelease);
        }

        return null;
    }

    /// <summary>
    /// Discovers map IDs under <paramref name="modRoot"/>/map/mapstudio and merges them with
    /// explicitly supplied map IDs.
    /// </summary>
    public static List<string> CollectMapIds(string modRoot, IEnumerable<string>? extraMaps)
    {
        var maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (extraMaps != null)
        {
            foreach (var raw in extraMaps)
            {
                var norm = ERWorldCreatorConstants.NormalizeMapId(raw);
                if (ERWorldCreatorConstants.IsValidErMapId(norm))
                    maps.Add(norm);
            }
        }

        if (!string.IsNullOrWhiteSpace(modRoot))
        {
            var mapStudioDir = Path.Combine(modRoot, "map", "mapstudio");
            if (Directory.Exists(mapStudioDir))
            {
                foreach (var file in Directory.EnumerateFiles(mapStudioDir, "m*"))
                {
                    var name = Path.GetFileName(file);
                    if (!name.EndsWith(".msb.dcx", StringComparison.OrdinalIgnoreCase)
                        && !name.EndsWith(".msb", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var stem = name.EndsWith(".msb.dcx", StringComparison.OrdinalIgnoreCase)
                        ? name[..^".msb.dcx".Length]
                        : name[..^".msb".Length];

                    var norm = ERWorldCreatorConstants.NormalizeMapId(stem);
                    if (ERWorldCreatorConstants.IsValidErMapId(norm))
                        maps.Add(norm);
                }
            }
        }

        return maps.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Builds the <c>ERMapMounter.ini</c> configuration file content.
    /// </summary>
    public static string BuildIniContent(string modRoot, IEnumerable<string>? extraMaps) =>
        BuildIniContent(modRoot, extraMaps, Path.Combine(Path.GetFullPath(modRoot), DeploySubfolder));

    /// <summary>
    /// Builds the <c>ERMapMounter.ini</c> configuration file content, writing a portable relative
    /// <c>ModRoot</c> when <paramref name="deployDir"/> resides inside <paramref name="modRoot"/>.
    /// </summary>
    public static string BuildIniContent(string modRoot, IEnumerable<string>? extraMaps, string? deployDir)
    {
        var fullModRoot = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string modRootSetting = fullModRoot;
        if (!string.IsNullOrWhiteSpace(deployDir))
        {
            var fullDeployDir = Path.GetFullPath(deployDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullDeployDir.StartsWith(fullModRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(fullDeployDir, fullModRoot, StringComparison.OrdinalIgnoreCase))
            {
                modRootSetting = Path.GetRelativePath(fullDeployDir, fullModRoot);
            }
        }

        var ids = CollectMapIds(fullModRoot, extraMaps);
        var sb = new StringBuilder();
        sb.AppendLine("; Generated by Smithbox ER World Creator");
        sb.AppendLine("[Paths]");
        sb.Append("ModRoot=").AppendLine(modRootSetting);
        sb.AppendLine();
        sb.AppendLine("[Maps]");
        sb.Append("ExtraMaps=").AppendLine(string.Join(",", ids));
        sb.AppendLine();
        sb.AppendLine("[Options]");
        sb.AppendLine("EnableHooks=1");
        sb.AppendLine("LogAllMapLoads=1");
        sb.AppendLine("AutoPatchInPlace=0");
        return sb.ToString();
    }

    /// <summary>
    /// Builds the ModEngine2 <c>config_eldenring.toml</c> snippet referencing the deployed DLL.
    /// </summary>
    public static string BuildModEngine2Snippet(string dllPath, string modRoot)
    {
        string tomlEntry = dllPath.Replace('\\', '/');
        var parentDir = Path.GetDirectoryName(Path.GetFullPath(modRoot));
        if (!string.IsNullOrEmpty(parentDir)
            && File.Exists(Path.Combine(parentDir, "config_eldenring.toml")))
        {
            tomlEntry = Path.GetRelativePath(parentDir, dllPath).Replace('\\', '/');
        }

        return $"external_dlls = [ \"{tomlEntry}\" ]";
    }

    /// <summary>
    /// Deploys <c>ERMapMounter.dll</c> and a tailored <c>ERMapMounter.ini</c> into
    /// <c>&lt;ProjectPath&gt;/ERMapMounter/</c> (or into an explicit <paramref name="targetDirOverride"/>).
    /// </summary>
    public static ERMapMounterDeployResult DeployToProject(
        ProjectEntry project,
        IEnumerable<string>? extraMaps = null,
        string? targetDirOverride = null)
    {
        if (project?.Descriptor == null || string.IsNullOrWhiteSpace(project.Descriptor.ProjectPath))
        {
            return new ERMapMounterDeployResult
            {
                Success = false,
                Error = "Active project has no valid ProjectPath."
            };
        }

        return DeployToDirectory(project.Descriptor.ProjectPath, extraMaps, targetDirOverride);
    }

    /// <summary>
    /// Core filesystem deployment implementation (also usable directly in unit tests).
    /// </summary>
    public static ERMapMounterDeployResult DeployToDirectory(
        string modRoot,
        IEnumerable<string>? extraMaps = null,
        string? targetDirOverride = null)
    {
        if (string.IsNullOrWhiteSpace(modRoot))
        {
            return new ERMapMounterDeployResult
            {
                Success = false,
                Error = "Mod root directory is empty."
            };
        }

        var sourceDll = FindCompiledDllPath();
        if (sourceDll == null)
        {
            return new ERMapMounterDeployResult
            {
                Success = false,
                Error = "Could not locate compiled ERMapMounter.dll (expected in native/win-x64/ERMapMounter.dll)."
            };
        }

        try
        {
            var fullModRoot = Path.GetFullPath(modRoot);
            Directory.CreateDirectory(fullModRoot);

            var deployDir = string.IsNullOrWhiteSpace(targetDirOverride)
                ? Path.Combine(fullModRoot, DeploySubfolder)
                : Path.GetFullPath(targetDirOverride);
            Directory.CreateDirectory(deployDir);

            var destDll = Path.Combine(deployDir, DllFileName);
            var destIni = Path.Combine(deployDir, IniFileName);

            File.Copy(sourceDll, destDll, overwrite: true);

            var maps = CollectMapIds(fullModRoot, extraMaps);
            var iniContent = BuildIniContent(fullModRoot, maps, deployDir);
            File.WriteAllText(destIni, iniContent, Encoding.UTF8);

            var snippet = BuildModEngine2Snippet(destDll, fullModRoot);
            return new ERMapMounterDeployResult
            {
                Success = true,
                DllPath = destDll,
                IniPath = destIni,
                ModEngine2Snippet = snippet,
                DiscoveredMaps = maps,
                Message = $"Deployed ERMapMounter.dll + ERMapMounter.ini ({maps.Count} map(s) tracked)."
            };
        }
        catch (Exception ex)
        {
            return new ERMapMounterDeployResult
            {
                Success = false,
                Error = $"Failed to deploy ERMapMounter.dll: {ex.Message}"
            };
        }
    }
}
