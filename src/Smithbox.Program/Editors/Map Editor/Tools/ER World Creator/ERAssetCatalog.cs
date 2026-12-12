using StudioCore.Application;
using StudioCore.Editors.MetadataEditor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public enum ERAssetCategory
{
    All = 0,
    AegAsset = 1,
    MapPiece = 2,
    EnemyChr = 3,
    CustomPrefab = 4
}

public sealed record ERAssetCatalogEntry(
    string Id,
    string DisplayName,
    ERAssetCategory Category,
    string SourceMapId,
    bool HasBuiltInCollision,
    IReadOnlyList<string> Tags)
{
    private string _searchableText;

    public bool IsFavorite { get; set; }
    public ERAssetPrefab PrefabData { get; init; }
    public bool IsDlc { get; init; }
    public bool IsCuratedHighlight { get; init; }
    public string ZoneLabel { get; init; } = "";
    public ERAssetThemeFlags Themes { get; init; }

    public string SearchableText => _searchableText ??= BuildSearchableText();

    private string BuildSearchableText()
    {
        var dlcHint = IsDlc ? " dlc sote shadow of the erdtree" : "";
        var raw = $"{Id} {DisplayName} {SourceMapId} {ZoneLabel} {string.Join(' ', Tags)}{dlcHint}";
        var normalized = raw.Replace('-', ' ').Replace('_', ' ');
        var compactId = Id.Replace("-", "").Replace("_", "");
        return $"{raw} {normalized} {compactId}";
    }
}

public sealed class ERAssetPrefabItem
{
    public string AssetId { get; set; } = "";
    public ERAssetCategory Category { get; set; } = ERAssetCategory.AegAsset;
    public string SourceMapId { get; set; } = "";
    public float[] LocalPosition { get; set; } = [0f, 0f, 0f];
    public float[] LocalRotation { get; set; } = [0f, 0f, 0f];
    public float[] Scale { get; set; } = [1f, 1f, 1f];
}

public sealed class ERAssetPrefab
{
    public string Name { get; set; } = "";
    public List<ERAssetPrefabItem> Items { get; set; } = new();

    public Vector3 GetPosition(int index)
    {
        var p = Items[index].LocalPosition;
        return p is { Length: >= 3 } ? new Vector3(p[0], p[1], p[2]) : Vector3.Zero;
    }

    public Vector3 GetRotation(int index)
    {
        var r = Items[index].LocalRotation;
        return r is { Length: >= 3 } ? new Vector3(r[0], r[1], r[2]) : Vector3.Zero;
    }

    public Vector3 GetScale(int index)
    {
        var s = Items[index].Scale;
        return s is { Length: >= 3 } ? new Vector3(s[0], s[1], s[2]) : Vector3.One;
    }
}

/// <summary>
/// Milestone 2 (M2.1) background global indexer for collision-ready AEG assets, MapPieces, Enemy chrs, and Custom Prefabs.
/// </summary>
public sealed class ERAssetCatalog
{
    private static readonly Regex MapPiecePrefixRegex = new(@"^(m\d{2}_\d{2}_\d{2}_\d{2})_", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private volatile IReadOnlyList<ERAssetCatalogEntry> _entries = Array.Empty<ERAssetCatalogEntry>();
    private volatile bool _isIndexing;
    private readonly object _indexLock = new();
    private Action _pendingIndex;
    private readonly HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ERAssetPrefab> _prefabs = new();

    public IReadOnlyList<ERAssetCatalogEntry> Entries => _entries;
    public bool IsIndexing => _isIndexing;
    public bool IsIndexed => _entries.Count > 0;
    public IReadOnlyList<ERAssetPrefab> Prefabs => _prefabs;

    public int CatalogVersion { get; private set; }
    public int AegCount { get; private set; }
    public int CollisionReadyAegCount { get; private set; }
    public int MapPieceCount { get; private set; }
    public int EnemyChrCount { get; private set; }
    public int DlcAegCount { get; private set; }
    public int DlcMapPieceCount { get; private set; }
    public int DlcTotalCount { get; private set; }
    public int WallCount { get; private set; }
    public int CastleCount { get; private set; }
    public int RockAndCliffCount { get; private set; }
    public int TreeAndFoliageCount { get; private set; }
    public int CuratedHighlightCount { get; private set; }

    public void StartBackgroundIndex(ProjectEntry project, bool refreshPending = false)
    {
        if (project == null || (_isIndexing && !refreshPending))
            return;

        // Capture locator collections on the UI thread. A completed import can arrive mid-scan.
        var assetEntries = project.Locator.AssetFiles.Entries.ToList();
        var havokAssetEntries = project.Locator.HavokAssetFiles.Entries.ToList();
        var mapPieceEntries = project.Locator.MapPieceFiles.Entries.ToList();
        var chrEntries = project.Locator.ChrFiles.Entries.ToList();
        var aliases = project.Handler?.ProjectData?.Aliases;
        var projectDir = project.Descriptor?.ProjectPath;

        void Index()
        {
            try
            {
                LoadPrefabsAndFavorites(projectDir);
                var built = BuildEntries(assetEntries, havokAssetEntries, mapPieceEntries, chrEntries, aliases, _favorites, _prefabs);
                ApplyBuiltEntries(built);
            }
            catch (Exception ex)
            {
                Smithbox.LogError(typeof(ERAssetCatalog), $"Failed to index ER Asset Catalog: {ex.Message}", ex);
            }
        }

        lock (_indexLock)
        {
            if (_isIndexing)
            {
                if (refreshPending)
                    _pendingIndex = Index;
                return;
            }
            _isIndexing = true;
        }

        Task.Run(() =>
        {
            Action next = Index;
            while (next != null)
            {
                next();
                lock (_indexLock)
                {
                    next = _pendingIndex;
                    _pendingIndex = null;
                    _isIndexing = next != null;
                }
            }
        });
    }

    public void IndexSynchronously(
        IEnumerable<FileDictionaryEntry> assetEntries,
        IEnumerable<FileDictionaryEntry> havokAssetEntries,
        IEnumerable<FileDictionaryEntry> mapPieceEntries,
        IEnumerable<FileDictionaryEntry> chrEntries,
        AliasStore aliases = null)
    {
        var built = BuildEntries(assetEntries, havokAssetEntries, mapPieceEntries, chrEntries, aliases, _favorites, _prefabs);
        ApplyBuiltEntries(built);
    }

    public static List<ERAssetCatalogEntry> BuildEntries(
        IEnumerable<FileDictionaryEntry> assetEntries,
        IEnumerable<FileDictionaryEntry> havokAssetEntries,
        IEnumerable<FileDictionaryEntry> mapPieceEntries,
        IEnumerable<FileDictionaryEntry> chrEntries,
        AliasStore aliases = null,
        IReadOnlySet<string> favorites = null,
        IEnumerable<ERAssetPrefab> prefabs = null)
    {
        var results = new List<ERAssetCatalogEntry>();
        var assetAliases = BuildAliasLookup(aliases, ProjectAliasType.Assets);
        var mapPieceAliases = BuildAliasLookup(aliases, ProjectAliasType.MapPieces);
        var mapNameAliases = BuildAliasLookup(aliases, ProjectAliasType.MapNames);
        var chrAliases = BuildAliasLookup(aliases, ProjectAliasType.Characters);

        // 1. Collect all AEG IDs that have at least a _h or _l geomhkxbnd collision binder
        var collisionAegIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (havokAssetEntries != null)
        {
            foreach (var hkx in havokAssetEntries)
            {
                var stem = StripHkxSuffix(hkx.Filename);
                if (!string.IsNullOrEmpty(stem))
                    collisionAegIds.Add(stem);
            }
        }

        // 2. Collision-Ready & Geometry Assets (AEG)
        var seenAeg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (assetEntries != null)
        {
            foreach (var entry in assetEntries)
            {
                var rawId = (entry.Filename ?? "").Trim();
                if (!rawId.StartsWith("aeg", StringComparison.OrdinalIgnoreCase))
                    continue;

                var upperId = rawId.ToUpperInvariant();
                if (!seenAeg.Add(upperId))
                    continue;

                bool hasCol = collisionAegIds.Contains(rawId);
                bool isDlc = ERAssetMetadataCatalog.IsDlcAsset(rawId, entry.Archive);
                assetAliases.TryGetValue(rawId, out var alias);
                ERAssetMetadataCatalog.TryGetCuratedAsset(upperId, out var curated);
                ERAssetMetadataCatalog.TryGetGroupInfo(upperId, out var groupInfo);

                var display = !string.IsNullOrWhiteSpace(alias?.Name)
                    ? alias.Name
                    : curated != null
                        ? curated.DisplayName
                        : groupInfo != null
                            ? groupInfo.DisplayName
                            : upperId;

                var zoneLabel = curated?.ZoneLabel ?? groupInfo?.ZoneLabel ?? "";
                var tags = MergeTags(
                    alias?.Tags,
                    curated?.Tags,
                    groupInfo?.Tags,
                    hasCol ? "collision-ready" : null,
                    isDlc ? "dlc" : null,
                    isDlc ? "sote" : null,
                    curated != null ? "featured" : null);

                var seedThemes = (curated?.Themes ?? ERAssetThemeFlags.None) | (groupInfo?.DefaultThemes ?? ERAssetThemeFlags.None);
                var themes = ERAssetMetadataCatalog.ClassifyThemesFromText($"{display} {zoneLabel} {string.Join(' ', tags)}", seedThemes);

                results.Add(new ERAssetCatalogEntry(upperId, display, ERAssetCategory.AegAsset, "", hasCol, tags)
                {
                    IsFavorite = favorites != null && favorites.Contains(MakeFavKey(ERAssetCategory.AegAsset, upperId)),
                    IsDlc = isDlc,
                    IsCuratedHighlight = curated != null,
                    ZoneLabel = zoneLabel,
                    Themes = themes
                });
            }
        }

        // 3. Map Pieces (mapbnd stems across maps)
        var seenMapPieces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (mapPieceEntries != null)
        {
            foreach (var entry in mapPieceEntries)
            {
                var stem = (entry.Filename ?? "").Trim();
                if (string.IsNullOrEmpty(stem) || !seenMapPieces.Add(stem))
                    continue;

                var m = MapPiecePrefixRegex.Match(stem);
                var sourceMap = m.Success ? m.Groups[1].Value.ToLowerInvariant() : "";
                bool isDlc = ERAssetMetadataCatalog.IsDlcMap(sourceMap, entry.Archive);

                mapPieceAliases.TryGetValue(stem, out var alias);
                string mapName = "";
                if (!string.IsNullOrEmpty(sourceMap))
                {
                    mapNameAliases.TryGetValue(sourceMap, out var mapAlias);
                    mapName = !string.IsNullOrWhiteSpace(mapAlias?.Name)
                        ? mapAlias.Name.Trim()
                        : ERAssetMetadataCatalog.GetFallbackMapName(sourceMap);
                }

                var pieceSuffix = !string.IsNullOrEmpty(sourceMap)
                    && stem.Length > sourceMap.Length + 1
                    && stem.StartsWith(sourceMap + "_", StringComparison.OrdinalIgnoreCase)
                    ? stem[(sourceMap.Length + 1)..]
                    : stem;

                var display = !string.IsNullOrWhiteSpace(alias?.Name)
                    ? alias.Name
                    : !string.IsNullOrWhiteSpace(mapName)
                        ? $"{mapName} — Piece {pieceSuffix}"
                        : stem;

                var zoneLabel = !string.IsNullOrWhiteSpace(mapName) ? mapName : sourceMap;
                var tags = MergeTags(
                    alias?.Tags,
                    null,
                    null,
                    "map-piece",
                    isDlc ? "dlc" : null,
                    isDlc ? "sote" : null);

                var themes = ERAssetMetadataCatalog.ClassifyThemesFromText($"{display} {zoneLabel} {string.Join(' ', tags)}");

                results.Add(new ERAssetCatalogEntry(stem, display, ERAssetCategory.MapPiece, sourceMap, false, tags)
                {
                    IsFavorite = favorites != null && favorites.Contains(MakeFavKey(ERAssetCategory.MapPiece, stem)),
                    IsDlc = isDlc,
                    ZoneLabel = zoneLabel,
                    Themes = themes
                });
            }
        }

        // 4. Enemies & NPCs (chr)
        var seenChr = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (chrEntries != null)
        {
            foreach (var entry in chrEntries)
            {
                var chrId = (entry.Filename ?? "").Trim().ToLowerInvariant();
                if (!chrId.StartsWith('c') || chrId.Length < 5 || !seenChr.Add(chrId))
                    continue;

                bool isDlc = ERAssetMetadataCatalog.IsDlcChr(chrId, entry.Archive);
                chrAliases.TryGetValue(chrId, out var alias);
                var display = !string.IsNullOrWhiteSpace(alias?.Name) ? alias.Name : chrId;
                var tags = MergeTags(
                    alias?.Tags,
                    null,
                    null,
                    isDlc ? "dlc" : null,
                    isDlc ? "sote" : null);

                results.Add(new ERAssetCatalogEntry(chrId, display, ERAssetCategory.EnemyChr, "", false, tags)
                {
                    IsFavorite = favorites != null && favorites.Contains(MakeFavKey(ERAssetCategory.EnemyChr, chrId)),
                    IsDlc = isDlc
                });
            }
        }

        // 5. Custom Prefabs
        if (prefabs != null)
        {
            foreach (var prefab in prefabs)
            {
                if (string.IsNullOrWhiteSpace(prefab?.Name))
                    continue;

                results.Add(new ERAssetCatalogEntry(
                    prefab.Name,
                    $"{prefab.Name} ({prefab.Items.Count} parts)",
                    ERAssetCategory.CustomPrefab,
                    "",
                    prefab.Items.All(i => i.Category == ERAssetCategory.AegAsset),
                    ["prefab"])
                {
                    IsFavorite = favorites != null && favorites.Contains(MakeFavKey(ERAssetCategory.CustomPrefab, prefab.Name)),
                    PrefabData = prefab
                });
            }
        }

        return results;
    }

    public List<ERAssetCatalogEntry> Query(
        ERAssetCategory category,
        string searchQuery,
        bool collisionReadyOnly,
        bool favoritesOnly,
        int maxResults = 250) =>
        Query(
            category,
            searchQuery,
            collisionReadyOnly,
            favoritesOnly,
            ERAssetSourceFilter.All,
            ERAssetThemeFilter.All,
            zoneFilter: "",
            featuredOnly: false,
            maxResults: maxResults);

    public List<ERAssetCatalogEntry> Query(
        ERAssetCategory category,
        string searchQuery,
        bool collisionReadyOnly,
        bool favoritesOnly,
        ERAssetSourceFilter sourceFilter,
        ERAssetThemeFilter themeFilter,
        string zoneFilter = "",
        bool featuredOnly = false,
        int maxResults = 0)
    {
        IEnumerable<ERAssetCatalogEntry> seq = _entries;

        if (category != ERAssetCategory.All)
            seq = seq.Where(e => e.Category == category);

        if (collisionReadyOnly)
            seq = seq.Where(e => e.HasBuiltInCollision);

        if (favoritesOnly)
            seq = seq.Where(e => e.IsFavorite);

        if (featuredOnly)
            seq = seq.Where(e => e.IsCuratedHighlight);

        if (sourceFilter == ERAssetSourceFilter.BaseGame)
            seq = seq.Where(e => !e.IsDlc);
        else if (sourceFilter == ERAssetSourceFilter.DlcShadowOfErdtree)
            seq = seq.Where(e => e.IsDlc);

        var themeFlag = ERAssetMetadataCatalog.ToFlag(themeFilter);
        if (themeFlag != ERAssetThemeFlags.None)
            seq = seq.Where(e => (e.Themes & themeFlag) != 0);

        if (!string.IsNullOrWhiteSpace(zoneFilter)
            && !string.Equals(zoneFilter, "All Zones", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(zoneFilter, "Belurat & Enir-Ilim", StringComparison.OrdinalIgnoreCase))
            {
                seq = seq.Where(e =>
                    e.ZoneLabel.Contains("Belurat", StringComparison.OrdinalIgnoreCase)
                    || e.ZoneLabel.Contains("Enir-Ilim", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                seq = seq.Where(e =>
                    string.Equals(e.ZoneLabel, zoneFilter, StringComparison.OrdinalIgnoreCase)
                    || e.ZoneLabel.Contains(zoneFilter, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var terms = searchQuery.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawTerm in terms)
            {
                var term = rawTerm;
                var normTerm = rawTerm.Replace('-', ' ').Replace('_', ' ');
                var compactTerm = rawTerm.Replace("-", "").Replace("_", "");
                seq = seq.Where(e =>
                    e.SearchableText.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(normTerm) && e.SearchableText.Contains(normTerm, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(compactTerm) && e.SearchableText.Contains(compactTerm, StringComparison.OrdinalIgnoreCase)));
            }
        }

        seq = seq
            .OrderByDescending(e => e.IsCuratedHighlight)
            .ThenByDescending(e => e.HasBuiltInCollision)
            .ThenByDescending(e => !string.Equals(e.DisplayName, e.Id, StringComparison.OrdinalIgnoreCase))
            .ThenBy(e => e.Id, StringComparer.OrdinalIgnoreCase);

        return maxResults > 0
            ? seq.Take(maxResults).ToList()
            : seq.ToList();
    }

    public void ToggleFavorite(ERAssetCatalogEntry entry, string projectDir = null)
    {
        if (entry == null)
            return;

        var key = MakeFavKey(entry.Category, entry.Id);
        if (entry.IsFavorite)
        {
            entry.IsFavorite = false;
            _favorites.Remove(key);
        }
        else
        {
            entry.IsFavorite = true;
            _favorites.Add(key);
        }

        CatalogVersion++;
        SavePrefabsAndFavorites(projectDir);
    }

    public void AddPrefab(ERAssetPrefab prefab, string projectDir = null)
    {
        if (prefab == null || string.IsNullOrWhiteSpace(prefab.Name) || prefab.Items.Count == 0)
            return;

        _prefabs.RemoveAll(p => string.Equals(p.Name, prefab.Name, StringComparison.OrdinalIgnoreCase));
        _prefabs.Add(prefab);

        var updated = _entries.Where(e => !(e.Category == ERAssetCategory.CustomPrefab
            && string.Equals(e.Id, prefab.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        updated.Add(new ERAssetCatalogEntry(
            prefab.Name,
            $"{prefab.Name} ({prefab.Items.Count} parts)",
            ERAssetCategory.CustomPrefab,
            "",
            prefab.Items.All(i => i.Category == ERAssetCategory.AegAsset),
            ["prefab"])
        {
            IsFavorite = _favorites.Contains(MakeFavKey(ERAssetCategory.CustomPrefab, prefab.Name)),
            PrefabData = prefab
        });
        _entries = updated;
        CatalogVersion++;

        SavePrefabsAndFavorites(projectDir);
    }

    public static string SerializeStateJson(IEnumerable<string> favorites, IEnumerable<ERAssetPrefab> prefabs)
    {
        var payload = new CatalogStateDto
        {
            Favorites = favorites?.ToList() ?? new List<string>(),
            Prefabs = prefabs?.ToList() ?? new List<ERAssetPrefab>()
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public static (List<string> Favorites, List<ERAssetPrefab> Prefabs) DeserializeStateJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (new List<string>(), new List<ERAssetPrefab>());

        var dto = JsonSerializer.Deserialize<CatalogStateDto>(json);
        return (dto?.Favorites ?? new List<string>(), dto?.Prefabs ?? new List<ERAssetPrefab>());
    }

    private void LoadPrefabsAndFavorites(string projectDir)
    {
        var path = GetStateFilePath(projectDir);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;

        try
        {
            var (favs, prefabs) = DeserializeStateJson(File.ReadAllText(path));
            _favorites.Clear();
            foreach (var f in favs) _favorites.Add(f);
            _prefabs.Clear();
            _prefabs.AddRange(prefabs);
        }
        catch
        {
            // Ignore malformed user catalog cache.
        }
    }

    private void SavePrefabsAndFavorites(string projectDir)
    {
        var path = GetStateFilePath(projectDir);
        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, SerializeStateJson(_favorites, _prefabs));
        }
        catch
        {
            // Non-fatal persistence failure.
        }
    }

    private static string GetStateFilePath(string projectDir) =>
        string.IsNullOrWhiteSpace(projectDir) ? null : Path.Combine(projectDir, ".smithbox", "er_world_creator_catalog.json");

    private void ApplyBuiltEntries(List<ERAssetCatalogEntry> built)
    {
        AegCount = built.Count(e => e.Category == ERAssetCategory.AegAsset);
        CollisionReadyAegCount = built.Count(e => e.Category == ERAssetCategory.AegAsset && e.HasBuiltInCollision);
        MapPieceCount = built.Count(e => e.Category == ERAssetCategory.MapPiece);
        EnemyChrCount = built.Count(e => e.Category == ERAssetCategory.EnemyChr);
        DlcAegCount = built.Count(e => e.Category == ERAssetCategory.AegAsset && e.IsDlc);
        DlcMapPieceCount = built.Count(e => e.Category == ERAssetCategory.MapPiece && e.IsDlc);
        DlcTotalCount = built.Count(e => e.IsDlc);
        WallCount = built.Count(e => (e.Themes & ERAssetThemeFlags.Walls) != 0);
        CastleCount = built.Count(e => (e.Themes & ERAssetThemeFlags.CastlesAndForts) != 0);
        RockAndCliffCount = built.Count(e => (e.Themes & ERAssetThemeFlags.RocksAndCliffs) != 0);
        TreeAndFoliageCount = built.Count(e => (e.Themes & ERAssetThemeFlags.TreesAndFoliage) != 0);
        CuratedHighlightCount = built.Count(e => e.IsCuratedHighlight);
        _entries = built;
        CatalogVersion++;
    }

    private static List<string> MergeTags(
        IReadOnlyList<string> primary,
        IReadOnlyList<string> secondary,
        IReadOnlyList<string> tertiary,
        params string[] extra)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();

        static void AddRange(IEnumerable<string> src, HashSet<string> set, List<string> dst)
        {
            if (src == null) return;
            foreach (var item in src)
            {
                if (!string.IsNullOrWhiteSpace(item) && set.Add(item.Trim()))
                    dst.Add(item.Trim());
            }
        }

        AddRange(primary, seen, list);
        AddRange(secondary, seen, list);
        AddRange(tertiary, seen, list);
        AddRange(extra, seen, list);
        return list;
    }

    private static string StripHkxSuffix(string filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
            return "";
        var f = filename.Trim();
        if (f.EndsWith("_h", StringComparison.OrdinalIgnoreCase) || f.EndsWith("_l", StringComparison.OrdinalIgnoreCase))
            return f[..^2];
        return f;
    }

    private static string MakeFavKey(ERAssetCategory cat, string id) => $"{cat}:{id}";

    private static Dictionary<string, AliasEntry> BuildAliasLookup(AliasStore aliases, ProjectAliasType type)
    {
        var map = new Dictionary<string, AliasEntry>(StringComparer.OrdinalIgnoreCase);
        if (aliases != null && aliases.TryGetValue(type, out var list) && list != null)
        {
            foreach (var a in list)
            {
                if (!string.IsNullOrWhiteSpace(a?.ID))
                    map.TryAdd(a.ID.Trim(), a);
            }
        }
        return map;
    }

    private sealed class CatalogStateDto
    {
        public List<string> Favorites { get; set; } = new();
        public List<ERAssetPrefab> Prefabs { get; set; } = new();
    }
}
