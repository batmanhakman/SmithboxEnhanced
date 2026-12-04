using SoulsFormats;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>
/// Shared Elden Ring format constants, VFS path helpers, Grace ID derivation, and surface/material presets
/// for the ER World Creator suite.
/// </summary>
public static class ERWorldCreatorConstants
{
    public const DCX.Type ErDcxType = DCX.Type.DCX_DFLT_10000_44_9;

    public const int ErFlverVersion = 0x2001A;
    public const int ErBtlVersion = 18;
    public const int ErBtlLightSize = 0xE8;
    public const GPARAM.GparamVersion ErGparamVersion = GPARAM.GparamVersion.V5;
    public const EMEVD.Game ErEmevdGame = EMEVD.Game.Sekiro;
    public const string ErBinderVersion = "07D7R6";
    public const int MsbeLayersVersion = 0x49;

    public const string GraceAssetModelName = "AEG099_060";
    public const int GraceEnemyNpcParamId = 10000000;
    public const int GraceEnemyThinkParamId = 1;
    public const int GraceEnemyTalkId = 1000;

    public const byte M60MinX = 32;
    public const byte M60MaxX = 57;
    public const byte M60MinZ = 30;
    public const byte M60MaxZ = 64;
    public const float OverworldTileSize = 256.0f;

    public const uint DefaultWalkableMaterialId = 2; // Rock / Stone
    public const byte DefaultSolidHitFilterId = 8;    // Normal solid

    public const string DefaultMatbinPath = @"M[AMSN].matbin";
    public const string DefaultDiffuseTexture = "AET000_001_a.tif";
    public const string DefaultNormalTexture = "AET000_001_n.tif";
    public const string DefaultMetallicTexture = "AET000_001_m.tif";

    public sealed record ERMapSlotPreset(string MapId, string Label, bool IsOverworld, string Notes);

    public sealed record ERCollisionSurfacePreset(string Name, uint HitMaterialId, byte HitFilterId, string Description);

    public sealed record ERMaterialPreset(
        string Name,
        string MatbinPath,
        string AlbedoTexture,
        string NormalTexture,
        string MetallicTexture);

    public readonly record struct ERGraceIds(
        uint AssetEntityId,
        uint EnemyEntityId,
        uint PlayerSpawnEntityId,
        uint EventFlagId,
        int BonfireWarpRowId,
        int LocationTextId);

    public static readonly IReadOnlyList<ERMapSlotPreset> MapSlotPresets =
    [
        new("m31_08_00_00", "m31_08_00_00 (Unused Cave Slot)", false, "Clean unused m31 mini-dungeon slot ideal for standalone custom worlds."),
        new("m32_03_00_00", "m32_03_00_00 (Unused Tunnel Slot)", false, "Clean unused m32 tunnel slot inside vanilla area 32."),
        new("m30_21_00_00", "m30_21_00_00 (Unused Catacomb Slot)", false, "Clean unused m30 catacomb slot beyond vanilla m30_20."),
        new("m17_00_00_00", "m17_00_00_00 (Unused Legacy Area m17)", false, "Completely unused ER legacy area prefix m17."),
        new("m11_72_00_00", "m11_72_00_00 (Unused Leyndell Cut Slot)", false, "Unused m11 sub-block slot."),
        new("m60_33_31_00", "m60_33_31_00 (m60 Overworld South-West Ocean)", true, "Empty ocean tile within vanilla m60 grid bounds (X=33, Z=31)."),
        new("m60_35_31_00", "m60_35_31_00 (m60 Overworld South Ocean)", true, "Empty ocean tile within vanilla m60 grid bounds (X=35, Z=31).")
    ];

    public static readonly ERCollisionSurfacePreset[] CollisionSurfacePresets =
    [
        new("Stone / Rock (Solid)", 2, 8, "Standard solid stone surface (HitMtrlParam=2, HitFilter=8)."),
        new("Cobblestone / Stock (Solid)", 1, 8, "Standard solid cobblestone surface (HitMtrlParam=1, HitFilter=8)."),
        new("Grass / Dirt (Solid)", 5, 8, "Solid dirt/grass footsteps (HitMtrlParam=5, HitFilter=8)."),
        new("Wood (Solid)", 4, 8, "Solid wooden surface (HitMtrlParam=4, HitFilter=8)."),
        new("Sand (Solid)", 3, 8, "Solid sand surface (HitMtrlParam=3, HitFilter=8)."),
        new("Iron / Metal (Solid)", 11, 8, "Solid metal grate/iron surface (HitMtrlParam=11, HitFilter=8)."),
        new("Water (Permeable)", 21, 9, "Walk-through water collision (HitMtrlParam=21, HitFilter=9)."),
        new("Killplane (Death Plane)", 0, 15, "Instant-death killplane (HitMtrlParam=0, HitFilter=15)."),
        new("Lethal Fall Volume", 0, 14, "Lethal fall plane (HitMtrlParam=0, HitFilter=14)."),
        new("Camera-Ignore (Solid No-Hi)", 2, 1, "Solid to characters while camera ignores hi-hit (HitMtrlParam=2, HitFilter=1)."),
        new("Fall Protection Wall", 0, 22, "Blocks player ledges while allowing projectiles (HitMtrlParam=0, HitFilter=22).")
    ];

    public static readonly ERMaterialPreset[] MaterialPresets =
    [
        new("ER Stone Blockout", @"M[AMSN].matbin", "AET000_001_a.tif", "AET000_001_n.tif", "AET000_001_m.tif"),
        new("ER Dungeon Slate", @"M[AMSN].matbin", "AET000_003_a.tif", "AET000_003_n.tif", "AET000_003_m.tif"),
        new("ER Grass / Dirt Terrain", @"M[AMSN].matbin", "AET000_005_a.tif", "AET000_005_n.tif", "AET000_005_m.tif"),
        new("ER Wood / Timber", @"M[AMSN].matbin", "AET000_008_a.tif", "AET000_008_n.tif", "AET000_008_m.tif"),
        new("ER System Gray Blockout", @"M[AMSN].matbin", "SYSTEX_White.tif", "SYSTEX_DummyNormal.tif", "SYSTEX_Black.tif")
    ];

    private static readonly Regex ErMapIdRegex = new(@"^m(\d{2})_(\d{2})_(\d{2})_(\d{2})$", RegexOptions.Compiled);

    public static string NormalizeMapId(string mapId) =>
        (mapId ?? "").Trim().ToLowerInvariant();

    public static bool IsValidErMapId(string mapId) =>
        !string.IsNullOrWhiteSpace(mapId) && ErMapIdRegex.IsMatch(NormalizeMapId(mapId));

    public static bool TryParseMapId(string mapId, out byte aa, out byte bb, out byte cc, out byte dd)
    {
        aa = bb = cc = dd = 0;
        var norm = NormalizeMapId(mapId);
        var m = ErMapIdRegex.Match(norm);
        if (!m.Success)
            return false;

        return byte.TryParse(m.Groups[1].Value, out aa)
            && byte.TryParse(m.Groups[2].Value, out bb)
            && byte.TryParse(m.Groups[3].Value, out cc)
            && byte.TryParse(m.Groups[4].Value, out dd);
    }

    public static int ToNumericMapId(string mapId)
    {
        if (!TryParseMapId(mapId, out var aa, out var bb, out var cc, out var dd))
            throw new ArgumentException($"Invalid ER map ID '{mapId}'.", nameof(mapId));

        return aa * 1_000_000 + bb * 10_000 + cc * 100 + dd;
    }

    public static bool IsOverworldMapId(string mapId) =>
        TryParseMapId(mapId, out var aa, out _, out _, out _) && (aa == 60 || aa == 61);

    public static bool IsWithinVanillaM60Bounds(byte x, byte z) =>
        x >= M60MinX && x <= M60MaxX && z >= M60MinZ && z <= M60MaxZ;

    public static ERGraceIds DeriveGraceEntityIds(string mapId)
    {
        if (!TryParseMapId(mapId, out var aa, out var bb, out var cc, out _))
            throw new ArgumentException($"Invalid ER map ID '{mapId}'.", nameof(mapId));

        if (aa == 60 || aa == 61)
        {
            // Guide - Mark of Grace.txt: For m60_ maps, XX prefix is 10 -> 10_BB_CC_0950 / 1950 / 0980.
            var tileBlock = (uint)(bb * 100 + cc);
            var baseEntity = 1_000_000_000u + tileBlock * 10_000u;
            var eventFlag = 76_000u + tileBlock;
            var warpRowId = 600_000 + (int)tileBlock;
            return new ERGraceIds(
                AssetEntityId: baseEntity + 1950u,
                EnemyEntityId: baseEntity + 950u,
                PlayerSpawnEntityId: baseEntity + 980u,
                EventFlagId: eventFlag,
                BonfireWarpRowId: warpRowId,
                LocationTextId: warpRowId);
        }

        var prefix = aa * 100 + bb;
        var baseLegacy = (uint)prefix * 10_000u;
        return new ERGraceIds(
            AssetEntityId: baseLegacy + 1950u,
            EnemyEntityId: baseLegacy + 950u,
            PlayerSpawnEntityId: baseLegacy + 980u,
            EventFlagId: (uint)prefix * 1_000u + 950u,
            BonfireWarpRowId: prefix * 100,
            LocationTextId: prefix * 100 + 10);
    }

    public static string GetMapFolderVfsPath(string mapId) =>
        $"/map/{mapId.Substring(0, 3)}/{mapId}";

    public static string GetMsbVfsPath(string mapId) =>
        $"/map/mapstudio/{mapId}.msb.dcx";

    public static string GetMapBndVfsPath(string mapId, string id6) =>
        $"/map/{mapId.Substring(0, 3)}/{mapId}/{mapId}_{id6}.mapbnd.dcx";

    public static string GetCollisionBhdVfsPath(string mapId, string type) =>
        $"/map/{mapId.Substring(0, 3)}/{mapId}/{type}{mapId.Substring(1)}.hkxbhd";

    public static string GetCollisionBdtVfsPath(string mapId, string type) =>
        $"/map/{mapId.Substring(0, 3)}/{mapId}/{type}{mapId.Substring(1)}.hkxbdt";

    public static string GetBtlVfsPath(string mapId) =>
        $"/map/{mapId.Substring(0, 3)}/{mapId}/{mapId}_0000.btl.dcx";

    public static string GetEmevdVfsPath(string mapId) =>
        $"/event/{mapId}.emevd.dcx";

    public static string GetGparamFileStem(string mapId)
    {
        if (TryParseMapId(mapId, out var aa, out var bb, out _, out _))
        {
            if (aa == 60 || aa == 61)
                return $"m{aa:D2}_00_0000";

            return $"m{aa:D2}_{bb:D2}_0000";
        }

        return "m60_00_0000";
    }

    public static string GetGparamVfsPath(string mapId) =>
        $"/param/drawparam/{GetGparamFileStem(mapId)}.gparam.dcx";

    public static string GetAssetGeomBndVfsPath(string aegId)
    {
        var norm = (aegId ?? "").Trim().ToLowerInvariant();
        var group = norm.Length >= 6 ? norm.Substring(0, 6) : norm;
        return $"/asset/aeg/{group}/{norm}.geombnd.dcx";
    }

    public static string GetAssetGeomHkxBndVfsPath(string aegId, string suffix)
    {
        var norm = (aegId ?? "").Trim().ToLowerInvariant();
        var group = norm.Length >= 6 ? norm.Substring(0, 6) : norm;
        return $"/asset/aeg/{group}/{norm}_{suffix}.geomhkxbnd.dcx";
    }

    public static string ToProjectRelativePath(string vfsPath) =>
        string.IsNullOrEmpty(vfsPath) ? "" : vfsPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);

    public static uint[] CreateFullGroupMask() =>
    [
        0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu,
        0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu
    ];
}
