using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using StudioCore.Editors.MetadataEditor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Veldrid.Utilities;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone2Tests
{
    private static FileDictionaryEntry MakeEntry(string filename, string folder = "", string ext = "", string archive = "Data0") => new()
    {
        Archive = archive,
        Filename = filename,
        Folder = folder,
        Path = string.IsNullOrEmpty(folder) ? $"/{filename}.{ext}" : $"{folder}/{filename}.{ext}",
        Extension = ext,
        Validated = true
    };

    [Fact]
    public void AssetCatalog_IndexesDetectsCollisionReadyAndQueriesCorrectly()
    {
        var assetEntries = new[]
        {
            MakeEntry("aeg099_060", "/asset/aeg/aeg099", "geombnd"),
            MakeEntry("aeg007_001", "/asset/aeg/aeg007", "geombnd"),
            MakeEntry("aeg099_999", "/asset/aeg/aeg099", "geombnd")
        };
        var havokEntries = new[]
        {
            MakeEntry("aeg099_060_l", "/asset/aeg/aeg099", "geomhkxbnd"),
            MakeEntry("aeg007_001_h", "/asset/aeg/aeg007", "geomhkxbnd")
        };
        var mapPieces = new[]
        {
            MakeEntry("m10_00_00_00_000100", "/map/m10/m10_00_00_00", "mapbnd"),
            MakeEntry("m31_00_00_00_000000", "/map/m31/m31_00_00_00", "mapbnd")
        };
        var chrs = new[]
        {
            MakeEntry("c2010", "/chr", "chrbnd"),
            MakeEntry("c4000", "/chr", "chrbnd")
        };

        var aliases = new AliasStore
        {
            [ProjectAliasType.Assets] =
            [
                new AliasEntry { ID = "aeg099_060", Name = "Site of Grace", Tags = ["grace", "bonfire"] },
                new AliasEntry { ID = "aeg007_001", Name = "Limgrave Ruin Pillar", Tags = ["ruins"] }
            ],
            [ProjectAliasType.Characters] =
            [
                new AliasEntry { ID = "c2010", Name = "Godrick Soldier", Tags = ["soldier"] }
            ],
            [ProjectAliasType.MapPieces] =
            [
                new AliasEntry { ID = "m10_00_00_00_000100", Name = "Stormveil Gatehouse", Tags = ["castle"] }
            ]
        };

        var catalog = new ERAssetCatalog();
        catalog.IndexSynchronously(assetEntries, havokEntries, mapPieces, chrs, aliases);

        Assert.Equal(3, catalog.AegCount);
        Assert.Equal(2, catalog.CollisionReadyAegCount);
        Assert.Equal(2, catalog.MapPieceCount);
        Assert.Equal(2, catalog.EnemyChrCount);

        var graceResults = catalog.Query(ERAssetCategory.AegAsset, "Grace", collisionReadyOnly: true, favoritesOnly: false);
        var grace = Assert.Single(graceResults);
        Assert.Equal("AEG099_060", grace.Id);
        Assert.True(grace.HasBuiltInCollision);

        var colOnlyAeg = catalog.Query(ERAssetCategory.AegAsset, "", collisionReadyOnly: true, favoritesOnly: false);
        Assert.Equal(2, colOnlyAeg.Count);
        Assert.DoesNotContain(colOnlyAeg, e => e.Id == "AEG099_999");

        var castleMp = catalog.Query(ERAssetCategory.MapPiece, "Stormveil", collisionReadyOnly: false, favoritesOnly: false);
        var mp = Assert.Single(castleMp);
        Assert.Equal("m10_00_00_00", mp.SourceMapId);

        catalog.ToggleFavorite(grace);
        var favs = catalog.Query(ERAssetCategory.All, "", collisionReadyOnly: false, favoritesOnly: true);
        Assert.Single(favs);
        Assert.Equal("AEG099_060", favs[0].Id);
    }

    [Fact]
    public void AssetPlacement_AddAegAssetAndEnemyChr_RoundTripsInMsbeWithVanillaDefaults()
    {
        var msb = ERMapScaffolder.BuildMinimalMsbe(
            "m31_08_00_00",
            new Vector3(0, 1, 0),
            includeSiteOfGrace: false,
            gracePosition: Vector3.Zero,
            out _);

        var ruinPart = ERAssetPlacementService.AddAegAssetToMsbe(
            msb,
            "aeg007_001",
            new Vector3(12f, 0f, -8f),
            new Vector3(0f, 45f, 0f),
            new Vector3(1.25f));

        var ruinPart2 = ERAssetPlacementService.AddAegAssetToMsbe(
            msb,
            "aeg007_001",
            new Vector3(16f, 0f, -8f));

        var enemyPart = ERAssetPlacementService.AddEnemyChrToMsbe(
            msb,
            "c2010",
            new Vector3(5f, 1f, 5f),
            npcParamId: 20100000,
            thinkParamId: 20100000);

        Assert.Equal("AEG007_001_0000", ruinPart.Name);
        Assert.Equal("AEG007_001_0001", ruinPart2.Name);
        Assert.NotEqual(ruinPart.InstanceID, ruinPart2.InstanceID);
        Assert.Equal("c2010_0000", enemyPart.Name);

        var reloaded = MSBE.Read(msb.Write());
        Assert.Contains(reloaded.Models.Assets, m => m.Name == "AEG007_001");
        Assert.Contains(reloaded.Models.Enemies, m => m.Name == "c2010");

        var asset = reloaded.Parts.Assets.Single(a => a.Name == "AEG007_001_0000");
        Assert.Equal(uint.MaxValue, asset.MapStudioLayer);
        Assert.Equal((byte)0, asset.isUsePartsDrawParamID);
        Assert.Equal(0, asset.PartsDrawParamID);
        Assert.Equal((short)-1, asset.UnkE3C);
        Assert.Equal(0xFFFFFFFFu, asset.DisplayDataStruct.DisplayGroups[0]);
        Assert.Equal(0xFFFFFFFFu, asset.DisplayDataStruct.AltDisplayGroupsMask[0]);
        Assert.Equal(0xFFFFFFFFu, asset.DisplayDataStruct.AltDrawGroupsMask[0]);
        Assert.Equal(-1, asset.DisplayGroupStruct.Condition);
        Assert.Equal((short)-1, asset.DisplayGroupStruct.Unk26);
        Assert.All(asset.DisplayGroupStruct.DispGroups, g => Assert.Equal(0u, g));
        Assert.Equal((byte)255, asset.UnkT12);
        Assert.Equal((short)-1, asset.AssetSfxParamRelativeID);
        Assert.Equal((short)-1, asset.UnkT1E);
        Assert.Equal(-1, asset.UnkModelMaskAndAnimID);
        Assert.Equal(-1, asset.UnkT5C);
        Assert.Equal(-1, asset.UnkT60);
        Assert.Equal(-1, asset.UnkT64);

        var enemy = reloaded.Parts.Enemies.Single(e => e.Name == "c2010_0000");
        Assert.Equal(20100000, enemy.NPCParamID);
        Assert.Equal(20100000, enemy.ThinkParamID);
        Assert.Equal((short)-1, enemy.UnkE3C);
        Assert.Equal(0xFFFFFFFFu, enemy.DisplayDataStruct.AltDrawGroupsMask[0]);
    }

    [Fact]
    public void GridSnapAndPrefabSerialization_RoundTripCleanly()
    {
        var snapped = ERAssetPlacementService.SnapPosition(new Vector3(3.7f, -1.2f, 8.4f), 2.0f);
        Assert.Equal(new Vector3(4.0f, -2.0f, 8.0f), snapped);

        var opts = new ERAssetPlacementOptions
        {
            UseGridSnap = true,
            GridSnapSize = 1.0f,
            RandomYaw = true,
            RandomScaleMin = 0.8f,
            RandomScaleMax = 1.2f
        };
        var (pos, rot, scale) = ERAssetPlacementService.ResolveTransform(
            new Vector3(1.6f, 0.4f, -2.3f),
            Vector3.Zero,
            Vector3.One,
            opts,
            new Random(42));
        Assert.Equal(new Vector3(2f, 0f, -2f), pos);
        Assert.InRange(rot.Y, 0f, 360f);
        Assert.InRange(scale.X, 0.8f, 1.2f);

        var prefab = new ERAssetPrefab
        {
            Name = "RuinCluster",
            Items =
            [
                new ERAssetPrefabItem
                {
                    AssetId = "AEG007_001",
                    Category = ERAssetCategory.AegAsset,
                    LocalPosition = [0f, 0f, 0f],
                    LocalRotation = [0f, 90f, 0f],
                    Scale = [1f, 1f, 1f]
                }
            ]
        };

        var json = ERAssetCatalog.SerializeStateJson(["AegAsset:AEG007_001"], [prefab]);
        var (favs, prefabs) = ERAssetCatalog.DeserializeStateJson(json);
        Assert.Single(favs);
        var loadedPrefab = Assert.Single(prefabs);
        Assert.Equal("RuinCluster", loadedPrefab.Name);
        Assert.Equal(new Vector3(0f, 90f, 0f), loadedPrefab.GetRotation(0));
    }

    [Fact]
    public void RaycastSurfaceAndNormalAlignment_SnapToBoxSideAndGroundPlane()
    {
        var box = new BoundingBox(new Vector3(-2f, 0f, -2f), new Vector3(2f, 4f, 2f));

        // Ray hitting +X side face of box
        var sideRay = new Ray(new Vector3(6f, 2f, 0f), new Vector3(-1f, 0f, 0f));
        bool hitSide = ERAssetPlacementService.RaycastSurface(sideRay, [box], out var hitPt, out var hitNormal);
        Assert.True(hitSide);
        Assert.Equal(2f, hitPt.X, 3);
        Assert.Equal(new Vector3(1f, 0f, 0f), hitNormal);

        var sideRot = ERAssetPlacementService.EulerDegreesFromUpNormal(hitNormal);
        Assert.True(sideRot.Length() > 45f);

        // Ray missing box and hitting ground plane Y=0
        var groundRay = new Ray(new Vector3(10f, 5f, 10f), Vector3.Normalize(new Vector3(0f, -1f, 0f)));
        var opts = new ERAssetPlacementOptions
        {
            UseGridSnap = true,
            GridSnapSize = 2.0f,
            AlignToSurfaceNormal = true
        };
        var (dropPos, dropRot, _) = ERAssetPlacementService.ResolveDropTransform(groundRay, [box], opts, new Random(1));
        Assert.Equal(new Vector3(10f, 0f, 10f), dropPos);
        Assert.Equal(Vector3.Zero, dropRot);
    }

    [Fact]
    public void AssetCatalog_IndexesDlcWallsCastlesNatureAndFiltersBySourceThemeAndZone()
    {
        var assetEntries = new[]
        {
            MakeEntry("aeg420_019", "/asset/aeg/aeg420", "geombnd", "dlc"),
            MakeEntry("aeg410_007", "/asset/aeg/aeg410", "geombnd", "dlc"),
            MakeEntry("aeg070_017", "/asset/aeg/aeg070", "geombnd", "dlc"),
            MakeEntry("aeg073_014", "/asset/aeg/aeg073", "geombnd", "dlc"),
            MakeEntry("aeg443_001", "/asset/aeg/aeg443", "geombnd", "dlc"),
            MakeEntry("aeg050_000", "/asset/aeg/aeg050", "geombnd", "dlc"),
            MakeEntry("aeg490_000", "/asset/aeg/aeg490", "geombnd", "dlc"),
            MakeEntry("aeg492_000", "/asset/aeg/aeg492", "geombnd", "dlc"),
            MakeEntry("aeg210_018", "/asset/aeg/aeg210", "geombnd", "data1"),
            MakeEntry("aeg004_005", "/asset/aeg/aeg004", "geombnd", "data1"),
            MakeEntry("aeg801_001", "/asset/aeg/aeg801", "geombnd", "data1")
        };
        var havokEntries = assetEntries
            .Select(a => MakeEntry($"{a.Filename}_h", a.Folder, "geomhkxbnd", a.Archive))
            .ToArray();
        var mapPieces = new[]
        {
            MakeEntry("m21_00_00_00_000100", "/map/m21/m21_00_00_00", "mapbnd", "dlc"),
            MakeEntry("m20_00_00_00_000200", "/map/m20/m20_00_00_00", "mapbnd", "dlc"),
            MakeEntry("m10_00_00_00_000300", "/map/m10/m10_00_00_00", "mapbnd", "data1")
        };

        var catalog = new ERAssetCatalog();
        catalog.IndexSynchronously(assetEntries, havokEntries, mapPieces, Array.Empty<FileDictionaryEntry>(), aliases: null);

        Assert.Equal(8, catalog.DlcAegCount);
        Assert.Equal(2, catalog.DlcMapPieceCount);
        Assert.Equal(10, catalog.DlcTotalCount);
        Assert.True(catalog.WallCount >= 5);
        Assert.True(catalog.CastleCount >= 6);
        Assert.True(catalog.RockAndCliffCount >= 2);
        Assert.True(catalog.TreeAndFoliageCount >= 3);

        var shadowKeepWall = catalog.Entries.Single(e => e.Id == "AEG420_019");
        Assert.True(shadowKeepWall.IsDlc);
        Assert.Equal("Shadow Keep", shadowKeepWall.ZoneLabel);
        Assert.NotEqual(shadowKeepWall.Id, shadowKeepWall.DisplayName);

        var dlcShadowKeepPiece = catalog.Entries.Single(e => e.Id == "m21_00_00_00_000100");
        Assert.True(dlcShadowKeepPiece.IsDlc);
        Assert.Contains("Shadow Keep", dlcShadowKeepPiece.DisplayName, StringComparison.OrdinalIgnoreCase);

        var dlcOnly = catalog.Query(ERAssetCategory.All, "", false, false, ERAssetSourceFilter.DlcShadowOfErdtree, ERAssetThemeFilter.All);
        Assert.Equal(10, dlcOnly.Count);
        Assert.All(dlcOnly, e => Assert.True(e.IsDlc));

        var baseOnly = catalog.Query(ERAssetCategory.All, "", false, false, ERAssetSourceFilter.BaseGame, ERAssetThemeFilter.All);
        Assert.Equal(4, baseOnly.Count);
        Assert.All(baseOnly, e => Assert.False(e.IsDlc));

        var wallMatches = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.Walls);
        Assert.Contains(wallMatches, e => e.Id == "AEG420_019");
        Assert.Contains(wallMatches, e => e.Id == "AEG210_018");

        var castleMatches = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.CastlesAndForts);
        Assert.Contains(castleMatches, e => e.Id == "AEG073_014");
        Assert.Contains(castleMatches, e => e.Id == "AEG210_018");

        var towerMatches = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.DlcShadowOfErdtree, ERAssetThemeFilter.TowersAndKeeps);
        Assert.Contains(towerMatches, e => e.Id == "AEG410_007");

        var rockMatches = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.RocksAndCliffs);
        Assert.Contains(rockMatches, e => e.Id == "AEG050_000");
        Assert.Contains(rockMatches, e => e.Id == "AEG004_005");

        var foliageMatches = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.TreesAndFoliage);
        Assert.Contains(foliageMatches, e => e.Id == "AEG490_000");
        Assert.Contains(foliageMatches, e => e.Id == "AEG492_000");
        Assert.Contains(foliageMatches, e => e.Id == "AEG801_001");

        var shadowKeepZone = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All, zoneFilter: "Shadow Keep");
        Assert.Single(shadowKeepZone);
        Assert.Equal("AEG420_019", shadowKeepZone[0].Id);
    }

    [Fact]
    public void AssetCatalog_CuratedHighlights_AreValidFormatUniqueAndCoverArchitectureNatureAndDlc()
    {
        var curated = ERAssetMetadataCatalog.CuratedAssets;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var idPattern = new Regex(@"^AEG\d{3}_\d{3}$", RegexOptions.Compiled);

        foreach (var item in curated)
        {
            Assert.Matches(idPattern, item.AssetId);
            Assert.True(seen.Add(item.AssetId), $"Duplicate curated AssetId '{item.AssetId}'.");
            Assert.False(string.IsNullOrWhiteSpace(item.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(item.ZoneLabel));
            Assert.NotEqual(ERAssetThemeFlags.None, item.Themes);
        }

        Assert.True(curated.Count(c => (c.Themes & ERAssetThemeFlags.Walls) != 0) >= 100);
        Assert.True(curated.Count(c => (c.Themes & ERAssetThemeFlags.CastlesAndForts) != 0) >= 100);
        Assert.True(curated.Count(c => (c.Themes & ERAssetThemeFlags.TowersAndKeeps) != 0) >= 100);
        Assert.True(curated.Count(c => (c.Themes & ERAssetThemeFlags.RocksAndCliffs) != 0) >= 25);
        Assert.True(curated.Count(c => (c.Themes & ERAssetThemeFlags.TreesAndFoliage) != 0) >= 25);
        Assert.True(curated.Count(c => c.IsDlc) >= 400);
    }

    [Fact]
    public void AssetCatalog_QueryUnlimited_DoesNotTruncateAt250()
    {
        var entries = Enumerable.Range(0, 320)
            .Select(i => MakeEntry($"aeg001_{i:D3}", "/asset/aeg/aeg001", "geombnd", "data1"))
            .ToArray();

        var catalog = new ERAssetCatalog();
        catalog.IndexSynchronously(entries, Array.Empty<FileDictionaryEntry>(), Array.Empty<FileDictionaryEntry>(), Array.Empty<FileDictionaryEntry>());

        var legacyCapped = catalog.Query(ERAssetCategory.AegAsset, "", false, false);
        Assert.Equal(250, legacyCapped.Count);

        var unlimited = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All, maxResults: 0);
        Assert.Equal(320, unlimited.Count);
    }

    [Fact]
    public void AssetCatalog_EnirIlimCloseUpModels_IndexedSearchableAndFilterable()
    {
        Assert.Contains("Enir-Ilim (Close-Up)", ERAssetMetadataCatalog.ZoneFilterChoices);

        var enirCloseUpCurated = ERAssetMetadataCatalog.CuratedAssets
            .Where(c => string.Equals(c.ZoneLabel, "Enir-Ilim (Close-Up)", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(enirCloseUpCurated.Count >= 80);
        Assert.Contains(enirCloseUpCurated, c => c.AssetId.StartsWith("AEG410_", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(enirCloseUpCurated, c => c.AssetId.StartsWith("AEG411_", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(enirCloseUpCurated, c => c.AssetId.StartsWith("AEG412_", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(enirCloseUpCurated, c => c.AssetId.StartsWith("AEG417_", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(enirCloseUpCurated, c => c.AssetId.StartsWith("AEG418_", StringComparison.OrdinalIgnoreCase));

        var sampleIds = new[]
        {
            "aeg410_801", "aeg411_129", "aeg412_085", "aeg417_013", "aeg418_141", "aeg410_007", "aeg064_001"
        };
        var assetEntries = sampleIds
            .Select(id => MakeEntry(id, $"/asset/aeg/{id[..6]}", "geombnd", "dlc"))
            .ToArray();
        var havokEntries = sampleIds
            .Select(id => MakeEntry($"{id}_h", $"/asset/aeg/{id[..6]}", "geomhkxbnd", "dlc"))
            .ToArray();

        var catalog = new ERAssetCatalog();
        catalog.IndexSynchronously(assetEntries, havokEntries, Array.Empty<FileDictionaryEntry>(), Array.Empty<FileDictionaryEntry>());

        var spaceSearch = catalog.Query(ERAssetCategory.AegAsset, "enir ilim", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All);
        Assert.Contains(spaceSearch, e => e.Id == "AEG410_801");
        Assert.Contains(spaceSearch, e => e.Id == "AEG417_013");
        Assert.Contains(spaceSearch, e => e.Id == "AEG418_141");

        var hyphenSearch = catalog.Query(ERAssetCategory.AegAsset, "enir-ilim", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All);
        Assert.Contains(hyphenSearch, e => e.Id == "AEG410_801");

        var idHyphenSearch = catalog.Query(ERAssetCategory.AegAsset, "aeg-410", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All);
        Assert.Contains(idHyphenSearch, e => e.Id == "AEG410_801");

        var closeUpSearch = catalog.Query(ERAssetCategory.AegAsset, "close up", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All);
        Assert.Contains(closeUpSearch, e => e.Id == "AEG412_085");

        var closeUpOnlyZone = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All, zoneFilter: "Enir-Ilim (Close-Up)");
        Assert.Equal(5, closeUpOnlyZone.Count);
        Assert.DoesNotContain(closeUpOnlyZone, e => e.Id == "AEG410_007");
        Assert.DoesNotContain(closeUpOnlyZone, e => e.Id == "AEG064_001");

        var combinedZone = catalog.Query(ERAssetCategory.AegAsset, "", false, false, ERAssetSourceFilter.All, ERAssetThemeFilter.All, zoneFilter: "Belurat & Enir-Ilim");
        Assert.Contains(combinedZone, e => e.Id == "AEG410_007");
        Assert.Contains(combinedZone, e => e.Id == "AEG410_801");
    }
}
