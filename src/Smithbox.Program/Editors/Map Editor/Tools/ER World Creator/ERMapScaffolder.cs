using Havok.Files;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MaterialEditor;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public enum ERWorldMode
{
    LegacyDungeon = 0,
    OverworldTileGrid = 1
}

public enum ERMapConflictStatus
{
    Clean = 0,
    VanillaConflict = 1,
    ProjectConflict = 2,
    OutOfOverworldBounds = 3,
    InvalidFormat = 4
}

public sealed record ERMapConflictEntry(string MapId, ERMapConflictStatus Status, string Notes);

public sealed class ERMapScaffoldOptions
{
    public ERWorldMode Mode { get; set; } = ERWorldMode.LegacyDungeon;
    public string MapId { get; set; } = "m31_08_00_00";
    public int GridWidth { get; set; } = 1;
    public int GridDepth { get; set; } = 1;

    public Vector3 PlayerSpawnPosition { get; set; } = new(0.0f, 1.0f, 0.0f);
    public bool IncludeSiteOfGrace { get; set; } = true;
    public Vector3 GraceOffset { get; set; } = new(3.0f, -1.0f, 3.0f);

    public bool IncludeStarterFloor { get; set; } = true;
    public Vector3 StarterFloorSize { get; set; } = new(32.0f, 1.0f, 32.0f);
    public string StarterPieceId6 { get; set; } = "000100";
    public ERWorldCreatorConstants.ERCollisionSurfacePreset StarterSurfacePreset { get; set; } = ERWorldCreatorConstants.CollisionSurfacePresets[0];
    public ERWorldCreatorConstants.ERMaterialPreset StarterMaterialPreset { get; set; } = ERWorldCreatorConstants.MaterialPresets[0];

    public bool IncludeEmevdGraceRegistration { get; set; } = true;
    public bool UpdateWorldLoadList { get; set; } = true;
    public bool UpdateEventFlagAllocList { get; set; } = true;
    public bool AutoRegisterParamsAndFmg { get; set; } = true;
    public string DisplayName { get; set; } = "Custom Realm";
    public string GraceName { get; set; } = "Custom Realm Grace";

    public bool OverwriteExisting { get; set; } = false;
    public bool LoadImmediately { get; set; } = true;
}

public sealed class ERScaffoldedFile
{
    public string VfsPath { get; init; } = "";
    public byte[] Bytes { get; init; } = Array.Empty<byte>();
}

public sealed class ERWorldBundle
{
    public string PrimaryMapId { get; init; } = "";
    public List<string> TileMapIds { get; } = new();
    public string GparamStem { get; init; } = "";
    public string GparamVfsPath { get; init; } = "";
    public ERWorldCreatorConstants.ERGraceIds PrimaryGraceIds { get; init; }
    public List<ERScaffoldedFile> Files { get; } = new();
    public List<string> StarterPieceStems { get; } = new();
    public List<ERCollisionValidationReport> ValidationReports { get; } = new();
}

public sealed class ERScaffoldResult
{
    public bool Success { get; set; }
    public string PrimaryMapId { get; set; } = "";
    public List<string> CreatedMapIds { get; } = new();
    public List<string> WrittenVfsPaths { get; } = new();
    public List<ERCollisionValidationReport> ValidationReports { get; } = new();
    public ERMapRegistrationResult RegistrationResult { get; set; }
    public string Error { get; set; }
}

/// <summary>
/// Scaffolds brand-new Elden Ring worlds (Legacy Dungeons & m60 Overworld Tile Grids) with valid MSBE,
/// Site of Grace, baseline V5 GPARAM, V18 BTL, RegisterBonfire EMEVD, Havok 2018 h/l BXF4 collision binders,
/// worldmsblist registration, and regulation/FMG entries (M1.1, M1.2, M1.3).
/// </summary>
public static class ERMapScaffolder
{
    private static readonly string[] BaselineGparamCandidates =
    [
        "/param/drawparam/m10_00_0000.gparam.dcx",
        "/param/drawparam/m60_00_0000.gparam.dcx",
        "/param/drawparam/m31_00_0000.gparam.dcx",
        "/param/drawparam/default.gparam.dcx"
    ];

    public static List<string> ExpandTargetMapIds(ERMapScaffoldOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var baseId = ERWorldCreatorConstants.NormalizeMapId(options.MapId);
        if (!ERWorldCreatorConstants.TryParseMapId(baseId, out var aa, out var bb, out var cc, out var dd))
            throw new ArgumentException($"Invalid Elden Ring map ID '{options.MapId}'. Expected mAA_BB_CC_DD.", nameof(options));

        if (options.Mode == ERWorldMode.LegacyDungeon)
            return [baseId];

        int w = Math.Clamp(options.GridWidth, 1, 4);
        int d = Math.Clamp(options.GridDepth, 1, 4);
        var tiles = new List<string>(w * d);

        for (int dz = 0; dz < d; dz++)
        {
            for (int dx = 0; dx < w; dx++)
            {
                int x = bb + dx;
                int z = cc + dz;
                if (x > 99 || z > 99)
                    throw new ArgumentOutOfRangeException(nameof(options), $"Overworld tile coordinates ({x}, {z}) exceed 2-digit tile format.");

                tiles.Add($"m{aa:D2}_{x:D2}_{z:D2}_{dd:D2}");
            }
        }

        return tiles;
    }

    public static List<ERMapConflictEntry> CheckMapConflicts(
        IEnumerable<string> targetMapIds,
        IReadOnlySet<string> vanillaMapIds,
        IReadOnlySet<string> projectMapIds)
    {
        var list = new List<ERMapConflictEntry>();
        foreach (var raw in targetMapIds)
        {
            var id = ERWorldCreatorConstants.NormalizeMapId(raw);
            if (!ERWorldCreatorConstants.TryParseMapId(id, out var aa, out var bb, out var cc, out _))
            {
                list.Add(new ERMapConflictEntry(id, ERMapConflictStatus.InvalidFormat, "Must match mXX_XX_XX_XX."));
                continue;
            }

            if (projectMapIds != null && projectMapIds.Contains(id))
            {
                list.Add(new ERMapConflictEntry(id, ERMapConflictStatus.ProjectConflict, "Map already exists in project folder."));
                continue;
            }

            if (vanillaMapIds != null && vanillaMapIds.Contains(id))
            {
                list.Add(new ERMapConflictEntry(id, ERMapConflictStatus.VanillaConflict, "Overlaps vanilla Elden Ring map."));
                continue;
            }

            if (aa == 60 && !ERWorldCreatorConstants.IsWithinVanillaM60Bounds(bb, cc))
            {
                list.Add(new ERMapConflictEntry(id, ERMapConflictStatus.OutOfOverworldBounds,
                    $"Tile ({bb}, {cc}) is outside vanilla m60 bounds X[{ERWorldCreatorConstants.M60MinX}..{ERWorldCreatorConstants.M60MaxX}], Z[{ERWorldCreatorConstants.M60MinZ}..{ERWorldCreatorConstants.M60MaxZ}]."));
                continue;
            }

            list.Add(new ERMapConflictEntry(id, ERMapConflictStatus.Clean, "Available slot."));
        }

        return list;
    }

    public static MSBE BuildMinimalMsbe(
        string mapId,
        Vector3 playerSpawnPosition,
        bool includeSiteOfGrace,
        Vector3 gracePosition,
        out ERWorldCreatorConstants.ERGraceIds graceIds)
    {
        graceIds = ERWorldCreatorConstants.DeriveGraceEntityIds(mapId);

        // Critical ER quirk: new MSBE() defaults Layers to Sekiro 0x23, while MSBE.Read asserts 0x49.
        var msb = new MSBE
        {
            Compression = ERWorldCreatorConstants.ErDcxType,
            Layers = new MSBE.EmptyParam(ERWorldCreatorConstants.MsbeLayersVersion, "LAYER_PARAM_ST")
        };

        // When a Grace is included, MSBE.ModelParam orders Enemies before Players on Write(),
        // MSB.ReambiguateName strips " {\d+}" on write (writing clean "c0000"), and MSB.DisambiguateNames
        // numbers the second "c0000" model (Model.Player) as "c0000 {2}".
        string playerModelRef = includeSiteOfGrace ? "c0000 {2}" : "c0000";

        msb.Models.Players.Add(new MSBE.Model.Player
        {
            Name = playerModelRef,
            SibPath = @"N:\GR\data\Model\chr\c0000\sib\c0000.sib"
        });

        var spawnPart = new MSBE.Part.Player
        {
            Name = "c0000_0000",
            ModelName = playerModelRef,
            SibPath = "",
            Position = playerSpawnPosition,
            Rotation = Vector3.Zero,
            Scale = Vector3.One,
            MapStudioLayer = uint.MaxValue,
            EntityID = 0,
            InstanceID = 0,
            isUsePartsDrawParamID = 0,
            PartsDrawParamID = 0,
            UnkE3C = -1,
            DisplayDataStruct = new MSBE.Part.DisplayDataStruct(),
            UnkStruct8 = new MSBE.Part.UnkStruct8(),
            TileLoadConfig = new MSBE.Part.TileLoadConfig { TileLoadConfig_Unk0C = -1, CullingHeightBehavior = -1 }
        };
        ApplyMapTileAndFullDisplay(spawnPart.DisplayDataStruct, spawnPart.TileLoadConfig, mapId);
        msb.Parts.Players.Add(spawnPart);

        if (includeSiteOfGrace)
        {
            msb.Models.Assets.Add(new MSBE.Model.Asset
            {
                Name = ERWorldCreatorConstants.GraceAssetModelName,
                SibPath = @"N:\GR\data\Asset\Environment\geometry\AEG099\AEG099_060\sib\AEG099_060.sib"
            });

            var graceAsset = new MSBE.Part.Asset
            {
                Name = $"{ERWorldCreatorConstants.GraceAssetModelName}_9000",
                ModelName = ERWorldCreatorConstants.GraceAssetModelName,
                SibPath = "",
                Position = gracePosition,
                Rotation = Vector3.Zero,
                Scale = Vector3.One,
                MapStudioLayer = uint.MaxValue,
                EntityID = graceIds.AssetEntityId,
                InstanceID = 9000,
                isUsePartsDrawParamID = 0,
                PartsDrawParamID = 0,
                IsDirLightShadowSrc = 1,
                IsShadowDest = 1,
                UnkE3C = -1,
                UnkT12 = 255,
                AssetSfxParamRelativeID = -1,
                UnkT1E = -1,
                UnkT24 = 255,
                UnkT25 = 255,
                UnkT26 = 255,
                UnkT27 = 255,
                PickUpItemLotParamID = -1,
                BreakItemLotParamID = -1,
                UnkModelMaskAndAnimID = -1,
                UnkT5C = -1,
                UnkT60 = -1,
                UnkT64 = -1,
                DisplayDataStruct = new MSBE.Part.DisplayDataStruct(),
                DisplayGroupStruct = new MSBE.Part.DisplayGroupStruct { Condition = -1, Unk26 = -1 },
                GparamConfigStruct = new MSBE.Part.GparamConfigStruct { LightSetID = -1, FogParamID = -1 },
                GrassConfigStruct = new MSBE.Part.GrassConfigStruct
                {
                    GrassConfigStruct_Unk18 = -1,
                    GrassConfigStruct_Unk1a = -1
                },
                UnkStruct8 = new MSBE.Part.UnkStruct8(),
                UnkStruct9 = new MSBE.Part.UnkStruct9(),
                TileLoadConfig = new MSBE.Part.TileLoadConfig { TileLoadConfig_Unk0C = -1, CullingHeightBehavior = -1 },
                UnkStruct11 = new MSBE.Part.UnkStruct11()
            };
            ApplyMapTileAndFullDisplay(graceAsset.DisplayDataStruct, graceAsset.TileLoadConfig, mapId);
            msb.Parts.Assets.Add(graceAsset);

            msb.Models.Enemies.Add(new MSBE.Model.Enemy
            {
                Name = "c0000",
                SibPath = @"N:\GR\data\Model\chr\c0000\sib\c0000.sib"
            });

            var graceEnemy = new MSBE.Part.Enemy
            {
                Name = "c0000_9000",
                ModelName = "c0000",
                SibPath = "",
                Position = gracePosition,
                Rotation = Vector3.Zero,
                Scale = Vector3.One,
                MapStudioLayer = uint.MaxValue,
                EntityID = graceIds.EnemyEntityId,
                InstanceID = 9000,
                isUsePartsDrawParamID = 0,
                PartsDrawParamID = 0,
                IsDirLightShadowSrc = 1,
                IsShadowDest = 1,
                UnkE3C = -1,
                ThinkParamID = ERWorldCreatorConstants.GraceEnemyThinkParamId,
                NPCParamID = ERWorldCreatorConstants.GraceEnemyNpcParamId,
                TalkID = ERWorldCreatorConstants.GraceEnemyTalkId,
                CollisionPartName = null,
                DisplayDataStruct = new MSBE.Part.DisplayDataStruct(),
                GparamConfigStruct = new MSBE.Part.GparamConfigStruct { LightSetID = -1, FogParamID = -1 },
                UnkStruct8 = new MSBE.Part.UnkStruct8(),
                TileLoadConfig = new MSBE.Part.TileLoadConfig { TileLoadConfig_Unk0C = -1, CullingHeightBehavior = -1 }
            };
            ApplyMapTileAndFullDisplay(graceEnemy.DisplayDataStruct, graceEnemy.TileLoadConfig, mapId);
            msb.Parts.Enemies.Add(graceEnemy);

            var warpSpawn = new MSBE.Part.Player
            {
                Name = "c0000_9001",
                ModelName = playerModelRef,
                SibPath = "",
                Position = gracePosition + new Vector3(0.0f, 0.25f, 1.5f),
                Rotation = Vector3.Zero,
                Scale = Vector3.One,
                MapStudioLayer = uint.MaxValue,
                EntityID = graceIds.PlayerSpawnEntityId,
                InstanceID = 9001,
                isUsePartsDrawParamID = 0,
                PartsDrawParamID = 0,
                UnkE3C = -1,
                DisplayDataStruct = new MSBE.Part.DisplayDataStruct(),
                UnkStruct8 = new MSBE.Part.UnkStruct8(),
                TileLoadConfig = new MSBE.Part.TileLoadConfig { TileLoadConfig_Unk0C = -1, CullingHeightBehavior = -1 }
            };
            ApplyMapTileAndFullDisplay(warpSpawn.DisplayDataStruct, warpSpawn.TileLoadConfig, mapId);
            msb.Parts.Players.Add(warpSpawn);
        }

        return msb;
    }

    public static BTL BuildEmptyBtl() => new()
    {
        Version = ERWorldCreatorConstants.ErBtlVersion,
        LightSize = ERWorldCreatorConstants.ErBtlLightSize,
        LongOffsets = true,
        Compression = ERWorldCreatorConstants.ErDcxType,
        Lights = new List<BTL.Light>()
    };

    public static GPARAM BuildBaselineGparam(Func<string, Memory<byte>?> tryReadVfs = null)
    {
        if (tryReadVfs != null)
        {
            foreach (var candidate in BaselineGparamCandidates)
            {
                try
                {
                    var data = tryReadVfs(candidate);
                    if (data is { Length: > 0 } raw)
                    {
                        var cloned = GPARAM.Read(raw);
                        cloned.Version = ERWorldCreatorConstants.ErGparamVersion;
                        cloned.WideStrings = true;
                        cloned.Unk0D = true;
                        cloned.Compression = ERWorldCreatorConstants.ErDcxType;
                        return cloned;
                    }
                }
                catch
                {
                    // Fall back to synthesized ER daylight GPARAM below.
                }
            }
        }

        var gparam = new GPARAM
        {
            Version = ERWorldCreatorConstants.ErGparamVersion,
            WideStrings = true,
            Unk0D = true,
            Count14 = 0,
            Data30 = Array.Empty<byte>(),
            UnkParamExtras = new List<GPARAM.UnkParamExtra>(),
            Unk40 = 1.0f,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        var lightSet = new GPARAM.Param
        {
            Key = "LightSet ParamEditor",
            Name = "Light Set",
            Comments = new List<string>()
        };
        lightSet.Fields.Add(CreateVector2Field("Directional Light Angle0", "Directional Light: Angle: 0",
            (0, new Vector2(0.75f, 0.75f)), (100, new Vector2(0.75f, 0.75f))));
        lightSet.Fields.Add(CreateVector4Field("Directional Light DiffColor0", "Directional Light: Diffuse Color: 0",
            (0, new Vector4(1.0f, 0.96f, 0.90f, 2.5f)), (100, new Vector4(1.0f, 0.96f, 0.90f, 2.5f))));
        lightSet.Fields.Add(CreateVector4Field("Directional Light SpecColor0", "Directional Light: Specular Color: 0",
            (0, new Vector4(1.0f, 0.98f, 0.94f, 1.5f)), (100, new Vector4(1.0f, 0.98f, 0.94f, 1.5f))));
        lightSet.Fields.Add(CreateVector4Field("Directional Light Hemi Color Up", "Directional Light: Hemisphere Color Up",
            (0, new Vector4(0.45f, 0.58f, 0.76f, 0.95f)), (100, new Vector4(0.45f, 0.58f, 0.76f, 0.95f))));
        lightSet.Fields.Add(CreateVector4Field("Directional Light Hemi Color Down", "Directional Light: Hemisphere Color Down",
            (0, new Vector4(0.24f, 0.22f, 0.20f, 0.65f)), (100, new Vector4(0.24f, 0.22f, 0.20f, 0.65f))));

        var toneMap = new GPARAM.Param
        {
            Key = "Tone Map[Yebis]",
            Name = "Tone Map",
            Comments = new List<string>()
        };
        toneMap.Fields.Add(CreateFloatField("Yebis-ToneMapExposure", "Yebis: Exposure", (0, 1.8f)));
        toneMap.Fields.Add(CreateFloatField("Yebis-Gamma", "Yebis: Gamma", (0, 2.2f)));
        toneMap.Fields.Add(CreateIntField("Yebis-ToneType", "Yebis: Tone Type", (0, 2)));
        toneMap.Fields.Add(CreateIntField("Yebis-AutoExposure", "Yebis: Enable Auto Exposure", (0, 0)));
        toneMap.Fields.Add(CreateFloatField("Yebis-MiddleGray", "Yebis: Middle Gray", (0, 0.18f)));
        toneMap.Fields.Add(CreateFloatField("Yebis-MinExposure", "Yebis: Minimum Exposure", (0, 0.5f)));
        toneMap.Fields.Add(CreateFloatField("Yebis-MaxExposure", "Yebis: Maximum Exposure", (0, 4.0f)));

        var settingInfo = new GPARAM.Param
        {
            Key = "Setting Info[Yebis]",
            Name = "Setting Info",
            Comments = new List<string>()
        };
        settingInfo.Fields.Add(CreateColorField("GS - BG Color-Data", "BG Color", (0, Color.FromArgb(255, 110, 138, 175))));

        gparam.Params.Add(lightSet);
        gparam.Params.Add(toneMap);
        gparam.Params.Add(settingInfo);
        return gparam;
    }

    public static EMEVD BuildStarterEmevd(bool registerGrace, uint eventFlagId, uint graceAssetEntityId)
    {
        var emevd = new EMEVD
        {
            Format = ERWorldCreatorConstants.ErEmevdGame,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        var event0 = new EMEVD.Event(0, EMEVD.Event.RestBehaviorType.Default);
        if (registerGrace)
        {
            // ER 2009[03] RegisterBonfire (24 bytes: s32 flag, s32 entity, f32 unk8, f32 unk12, s32 unk16, s32 unk20)
            var argBytes = new byte[24];
            BitConverter.TryWriteBytes(argBytes.AsSpan(0, 4), unchecked((int)eventFlagId));
            BitConverter.TryWriteBytes(argBytes.AsSpan(4, 4), unchecked((int)graceAssetEntityId));
            BitConverter.TryWriteBytes(argBytes.AsSpan(8, 4), 0.0f);
            BitConverter.TryWriteBytes(argBytes.AsSpan(12, 4), 0.0f);
            BitConverter.TryWriteBytes(argBytes.AsSpan(16, 4), 0);
            BitConverter.TryWriteBytes(argBytes.AsSpan(20, 4), 5);

            event0.Instructions.Add(new EMEVD.Instruction(2009, 3, argBytes));
        }

        emevd.Events.Add(event0);
        return emevd;
    }

    public static (byte[] Bhd, byte[] Bdt) BuildCollisionBinder(params (string InnerName, byte[] RawHkxBytes)[] entries)
    {
        var bxf = new BXF4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            PadHeaderEnd = true
        };

        for (int i = 0; i < entries.Length; i++)
        {
            var (innerName, rawBytes) = entries[i];
            var dcxBytes = DCX.Compress(rawBytes, ERWorldCreatorConstants.ErDcxType);
            bxf.Files.Add(new BinderFile(Binder.FileFlags.Flag1, i, innerName, dcxBytes)
            {
                CompressionType = DCX.Type.None
            });
        }

        bxf.Write(out byte[] bhd, out byte[] bdt);
        return (bhd, bdt);
    }

    public static byte[] AppendToWorldLoadList(byte[] existingDcxBytes, IEnumerable<string> mapIds)
    {
        LoadList list;
        if (existingDcxBytes != null && existingDcxBytes.Length > 0)
        {
            var raw = DCX.Is(existingDcxBytes) ? DCX.Decompress(existingDcxBytes).ToArray() : existingDcxBytes;
            list = LoadList.Read(raw);
        }
        else
        {
            list = new LoadList();
        }

        var existingPaths = list.Lines
            .Where(l => l.IsEnabledEntry)
            .Select(l => l.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var mapId in mapIds)
        {
            var entryPath = $"map:/MapStudio/{mapId}.msb";
            if (!existingPaths.Contains(entryPath))
            {
                list.Lines.Add(new LoadListLine(entryPath));
                existingPaths.Add(entryPath);
            }
        }

        return DCX.Compress(list.Write(), ERWorldCreatorConstants.ErDcxType);
    }

    public static byte[] AppendToEventFlagAllocList(byte[] existingDcxBytes, IEnumerable<string> mapIds, int minStartIndex = 128)
    {
        var lines = new List<string>();
        var existingMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int maxIndex = minStartIndex - 1;

        if (existingDcxBytes != null && existingDcxBytes.Length > 0)
        {
            var raw = DCX.Is(existingDcxBytes) ? DCX.Decompress(existingDcxBytes).ToArray() : existingDcxBytes;
            var text = System.Text.Encoding.UTF8.GetString(raw);
            foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
            {
                var line = rawLine.TrimEnd();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                lines.Add(line);
                var parts = line.Split(',');
                if (parts.Length >= 2)
                {
                    if (int.TryParse(parts[0].Trim(), out int idx) && idx > maxIndex)
                        maxIndex = idx;

                    existingMaps.Add(parts[1].Trim());
                }
            }
        }

        int nextIndex = maxIndex + 1;
        foreach (var mapId in mapIds)
        {
            if (string.IsNullOrWhiteSpace(mapId) || existingMaps.Contains(mapId))
                continue;

            // Keep slot < 14667 (max index 399: 11067 + 399*9 + 8 = 14666)
            if (nextIndex >= 400)
                break;

            lines.Add($"{nextIndex},{mapId},0");
            existingMaps.Add(mapId);
            nextIndex++;
        }

        var outputText = string.Join("\r\n", lines) + "\r\n";
        return DCX.Compress(System.Text.Encoding.UTF8.GetBytes(outputText), ERWorldCreatorConstants.ErDcxType);
    }

    public static ERWorldBundle BuildWorldBundle(
        ERMapScaffoldOptions options,
        Func<string, Memory<byte>?> tryReadVfs = null,
        MaterialBank materialBank = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        var tileIds = ExpandTargetMapIds(options);
        var primaryMapId = tileIds[0];
        var gparamStem = ERWorldCreatorConstants.GetGparamFileStem(primaryMapId);
        var gparamVfs = ERWorldCreatorConstants.GetGparamVfsPath(primaryMapId);
        var id6 = string.IsNullOrWhiteSpace(options.StarterPieceId6) ? "000100" : options.StarterPieceId6.Trim();
        var surfacePreset = options.StarterSurfacePreset ?? ERWorldCreatorConstants.CollisionSurfacePresets[0];
        var materialPreset = options.StarterMaterialPreset ?? ERWorldCreatorConstants.MaterialPresets[0];

        var primaryGraceIds = ERWorldCreatorConstants.DeriveGraceEntityIds(primaryMapId);
        var bundle = new ERWorldBundle
        {
            PrimaryMapId = primaryMapId,
            GparamStem = gparamStem,
            GparamVfsPath = gparamVfs,
            PrimaryGraceIds = primaryGraceIds
        };
        bundle.TileMapIds.AddRange(tileIds);

        // Shared baseline GPARAM V5
        var gparam = BuildBaselineGparam(tryReadVfs);
        bundle.Files.Add(new ERScaffoldedFile
        {
            VfsPath = gparamVfs,
            Bytes = gparam.Write()
        });

        for (int tileIndex = 0; tileIndex < tileIds.Count; tileIndex++)
        {
            var mapId = tileIds[tileIndex];
            bool isPrimary = tileIndex == 0;
            bool placeGraceOnTile = isPrimary && options.IncludeSiteOfGrace;

            var msb = BuildMinimalMsbe(
                mapId,
                options.PlayerSpawnPosition,
                placeGraceOnTile,
                options.PlayerSpawnPosition + options.GraceOffset,
                out var tileGraceIds);

            var btl = BuildEmptyBtl();
            var emevd = BuildStarterEmevd(
                placeGraceOnTile && options.IncludeEmevdGraceRegistration,
                tileGraceIds.EventFlagId,
                tileGraceIds.AssetEntityId);

            var hiEntries = new List<(string InnerName, byte[] RawHkxBytes)>();
            var loEntries = new List<(string InnerName, byte[] RawHkxBytes)>();

            if (options.IncludeStarterFloor)
            {
                var stem = $"{mapId}_{id6}";
                var pieceModel = $"m{id6}";
                var colModel = $"h{id6}";
                bundle.StarterPieceStems.Add(stem);

                var floorSize = options.Mode == ERWorldMode.OverworldTileGrid
                    ? new Vector3(
                        MathF.Max(options.StarterFloorSize.X, 64.0f),
                        MathF.Max(options.StarterFloorSize.Y, 0.5f),
                        MathF.Max(options.StarterFloorSize.Z, 64.0f))
                    : options.StarterFloorSize;

                var spec = ERCustomShapeBuilder.CreateStarterFloorSpec(
                    floorSize.X, floorSize.Y, floorSize.Z, materialPreset);

                var flver = ERCustomShapeBuilder.BuildFlver2(stem, spec, materialBank);
                ERCustomShapeBuilder.TryLoadEmbeddedAetTpf(tryReadVfs, spec.AlbedoTexture, out var embeddedTpf, out var embeddedTpfName);
                var mapBndBytes = ERCustomShapeBuilder.PackMapBnd(mapId, id6, flver, embeddedTpf, embeddedTpfName);

                bundle.Files.Add(new ERScaffoldedFile
                {
                    VfsPath = ERWorldCreatorConstants.GetMapBndVfsPath(mapId, id6),
                    Bytes = mapBndBytes
                });

                msb.Models.MapPieces.Add(new MSBE.Model.MapPiece
                {
                    Name = pieceModel,
                    SibPath = $@"N:\GR\data\Model\map\{mapId}\sib\{pieceModel}.sib"
                });

                msb.Parts.MapPieces.Add(ERCustomShapeBuilder.BuildErMapPiecePart(
                    $"{pieceModel}_0000", pieceModel, mapId, Vector3.Zero));

                var geom = ERHavokCollisionBuilder.ExtractFromFlver2(
                    flver,
                    Matrix4x4.Identity,
                    surfacePreset.HitMaterialId,
                    flipWinding: true);

                var (hiDoc, loDoc) = ERHavokCollisionBuilder.BuildHiAndLoDocuments(
                    geom, mapId, id6, surfacePreset.HitMaterialId);

                var hiFileName = $"h{mapId.Substring(1)}_{id6}.hkx.dcx";
                var loFileName = $"l{mapId.Substring(1)}_{id6}.hkx.dcx";

                var hiReport = ERHavokCollisionValidator.ValidateDocument(hiDoc, hiFileName, geom.TriangleCount);
                var loReport = ERHavokCollisionValidator.ValidateDocument(loDoc, loFileName, geom.TriangleCount);
                bundle.ValidationReports.Add(hiReport);
                bundle.ValidationReports.Add(loReport);

                if (!hiReport.IsValid)
                    throw new InvalidDataException($"Starter Hi-res Havok 2018 collision failed validation: {string.Join("; ", hiReport.Errors)}");
                if (!loReport.IsValid)
                    throw new InvalidDataException($"Starter Lo-res Havok 2018 collision failed validation: {string.Join("; ", loReport.Errors)}");

                hiEntries.Add(($@"{mapId}\{hiFileName}", HavokFile.Write(hiDoc)));
                loEntries.Add(($@"{mapId}\{loFileName}", HavokFile.Write(loDoc)));

                msb.Models.Collisions.Add(new MSBE.Model.Collision
                {
                    Name = colModel,
                    SibPath = $@"N:\GR\data\Model\map\{mapId}\hkt\{colModel}.hkt"
                });

                msb.Parts.Collisions.Add(ERHavokCollisionBuilder.BuildErCollisionPart(
                    $"{colModel}_0000", colModel, mapId, Vector3.Zero, Vector3.Zero,
                    surfacePreset.HitFilterId,
                    locationTextId: isPrimary ? primaryGraceIds.LocationTextId : -1));

                if (placeGraceOnTile && msb.Parts.Enemies.Count > 0)
                    msb.Parts.Enemies[0].CollisionPartName = $"{colModel}_0000";
            }

            var (hBhd, hBdt) = BuildCollisionBinder(hiEntries.ToArray());
            var (lBhd, lBdt) = BuildCollisionBinder(loEntries.ToArray());
            var (fBhd, fBdt) = BuildCollisionBinder();

            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetMsbVfsPath(mapId),
                Bytes = msb.Write()
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetBtlVfsPath(mapId),
                Bytes = btl.Write()
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetEmevdVfsPath(mapId),
                Bytes = emevd.Write()
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, "h"),
                Bytes = hBhd
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetCollisionBdtVfsPath(mapId, "h"),
                Bytes = hBdt
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, "l"),
                Bytes = lBhd
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetCollisionBdtVfsPath(mapId, "l"),
                Bytes = lBdt
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, "f"),
                Bytes = fBhd
            });
            bundle.Files.Add(new ERScaffoldedFile
            {
                VfsPath = ERWorldCreatorConstants.GetCollisionBdtVfsPath(mapId, "f"),
                Bytes = fBdt
            });

            if (tryReadVfs != null)
                AppendVanillaSupportFiles(bundle, mapId, tryReadVfs);
        }

        return bundle;
    }

    private static void AppendVanillaSupportFiles(ERWorldBundle bundle, string mapId, Func<string, Memory<byte>?> tryReadVfs)
    {
        const string templateMap = "m31_00_00_00";
        var mapFolder = ERWorldCreatorConstants.GetMapFolderVfsPath(mapId);

        // Intentionally skip copying template .mfr.dcx: m31's MFR frustum bounds sit far from custom origin geometry and cull it.
        foreach (var tier in new[] { "high", "middle", "low" })
        {
            var ivSrc = $"/map/m31/{templateMap}/{templateMap}_{tier}.ivinfobnd.dcx";
            if (tryReadVfs(ivSrc) is { Length: > 0 } ivRaw)
            {
                try
                {
                    using var bnd = BND4.Read(ivRaw);
                    bnd.Compression = ERWorldCreatorConstants.ErDcxType;
                    foreach (var f in bnd.Files)
                        f.Name = f.Name.Replace(templateMap, mapId, StringComparison.OrdinalIgnoreCase);

                    bundle.Files.Add(new ERScaffoldedFile
                    {
                        VfsPath = $"{mapFolder}/{mapId}_{tier}.ivinfobnd.dcx",
                        Bytes = bnd.Write()
                    });
                }
                catch
                {
                    // Skip if template ivinfobnd cannot be repacked cleanly.
                }
            }
        }
    }

    public static ERScaffoldResult ScaffoldIntoProject(MapEditorView view, ERMapScaffoldOptions options)
    {
        var result = new ERScaffoldResult();

        if (view?.Project == null)
        {
            result.Error = "No active project is loaded.";
            return result;
        }

        var project = view.Project;
        if (project.Descriptor.ProjectType is not ProjectType.ER)
        {
            result.Error = "ER World Scaffolder only targets Elden Ring projects.";
            return result;
        }

        try
        {
            var materialBank = project.Handler.MaterialData?.PrimaryBank;
            var bundle = BuildWorldBundle(
                options,
                vfsPath => project.VFS.FS.FileExists(vfsPath) ? project.VFS.FS.ReadFile(vfsPath) : null,
                materialBank);

            result.PrimaryMapId = bundle.PrimaryMapId;
            result.CreatedMapIds.AddRange(bundle.TileMapIds);
            result.ValidationReports.AddRange(bundle.ValidationReports);

            if (!options.OverwriteExisting)
            {
                var conflicts = bundle.Files
                    .Select(f => f.VfsPath)
                    .Where(p => !string.Equals(p, bundle.GparamVfsPath, StringComparison.OrdinalIgnoreCase))
                    .Where(p => project.VFS.ProjectFS.FileExists(p))
                    .ToList();

                if (conflicts.Count > 0)
                {
                    result.Error = $"Target map already has files in project ({string.Join(", ", conflicts.Take(3))}). Enable 'Overwrite Existing' to replace them.";
                    return result;
                }
            }

            foreach (var file in bundle.Files)
            {
                var relPath = ERWorldCreatorConstants.ToProjectRelativePath(file.VfsPath);
                if (options.OverwriteExisting && project.VFS.ProjectFS.FileExists(file.VfsPath))
                {
                    var backupData = project.VFS.ProjectFS.ReadFile(file.VfsPath);
                    if (backupData != null)
                        project.VFS.ProjectFS.WriteFile(relPath + ".bak", backupData.Value.ToArray());
                }

                project.VFS.ProjectFS.WriteFile(relPath, file.Bytes);
                result.WrittenVfsPaths.Add(file.VfsPath);
            }

            if (options.UpdateWorldLoadList)
            {
                string[] loadListCandidates =
                [
                    "/map/worldmsblist.worldloadlistlist.dcx",
                    "/map/worldmsblist_dlc01.worldloadlistlist.dcx",
                    "/map/worldmsblist_dlc02.worldloadlistlist.dcx"
                ];

                foreach (var loadListVfs in loadListCandidates)
                {
                    bool exists = project.VFS.FS.FileExists(loadListVfs);
                    if (!exists && loadListVfs != "/map/worldmsblist_dlc02.worldloadlistlist.dcx")
                        continue;

                    byte[] existing = exists ? project.VFS.FS.ReadFile(loadListVfs)?.ToArray() : null;
                    var updatedLoadList = AppendToWorldLoadList(existing, bundle.TileMapIds);
                    project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(loadListVfs), updatedLoadList);
                    result.WrittenVfsPaths.Add(loadListVfs);
                }
            }

            if (options.UpdateEventFlagAllocList)
            {
                var legacyIds = bundle.TileMapIds.Where(id => !ERWorldCreatorConstants.IsOverworldMapId(id)).ToList();
                if (legacyIds.Count > 0)
                {
                    const string legacyAllocDlc02 = "/event/eventflag/legacymap_dlc02.eventflagalloclist.dcx";
                    byte[] existing = project.VFS.FS.FileExists(legacyAllocDlc02)
                        ? project.VFS.FS.ReadFile(legacyAllocDlc02)?.ToArray()
                        : null;
                    var updatedAlloc = AppendToEventFlagAllocList(existing, legacyIds);
                    project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(legacyAllocDlc02), updatedAlloc);
                    result.WrittenVfsPaths.Add(legacyAllocDlc02);
                }

                var openIds = bundle.TileMapIds.Where(ERWorldCreatorConstants.IsOverworldMapId).ToList();
                if (openIds.Count > 0)
                {
                    const string openAllocDlc02 = "/event/eventflag/openmap_dlc02.eventflagalloclist.dcx";
                    byte[] existing = project.VFS.FS.FileExists(openAllocDlc02)
                        ? project.VFS.FS.ReadFile(openAllocDlc02)?.ToArray()
                        : null;
                    var updatedAlloc = AppendToEventFlagAllocList(existing, openIds);
                    project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(openAllocDlc02), updatedAlloc);
                    result.WrittenVfsPaths.Add(openAllocDlc02);
                }
            }

            RegisterScaffoldedFilesInLocator(project, bundle, options.StarterPieceId6);

            if (options.AutoRegisterParamsAndFmg)
            {
                var regReq = ERMapRegistrationRequest.FromMapId(
                    bundle.PrimaryMapId,
                    options.DisplayName,
                    options.GraceName,
                    options.PlayerSpawnPosition + options.GraceOffset);
                result.RegistrationResult = ERMapRegistrationService.RegisterInProject(project, regReq);
            }

            view.GparamLightingBank?.ClearCache();
            foreach (var mapId in bundle.TileMapIds)
                EnsureMapBankEntry(project, mapId, ERWorldCreatorConstants.GetMsbVfsPath(mapId));

            view.MapListView?.RefreshMapList();

            if (options.LoadImmediately)
            {
                if (view.Selection.GetMapContainerFromMapID(bundle.PrimaryMapId) != null)
                    view.Universe.UnloadMap(bundle.PrimaryMapId, false);

                view.Universe.LoadMap(bundle.PrimaryMapId, selectOnLoad: true);
            }

            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"ER world scaffolding failed: {ex.Message}";
            Smithbox.LogError(typeof(ERMapScaffolder), result.Error, ex);
            return result;
        }
    }

    private static void RegisterScaffoldedFilesInLocator(ProjectEntry project, ERWorldBundle bundle, string starterId6)
    {
        AddLocatorEntryIfMissing(project.Locator.GparamFiles, bundle.GparamVfsPath, bundle.GparamStem, "gparam");

        foreach (var mapId in bundle.TileMapIds)
        {
            AddLocatorEntryIfMissing(project.Locator.MapFiles, ERWorldCreatorConstants.GetMsbVfsPath(mapId), mapId, "msb");
            AddLocatorEntryIfMissing(project.Locator.LightFiles, ERWorldCreatorConstants.GetBtlVfsPath(mapId), $"{mapId}_0000", "btl");

            ERHavokCollisionBuilder.RegisterCollisionBinderLocatorEntry(
                project, ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, "h"), $"h{mapId.Substring(1)}");
            ERHavokCollisionBuilder.RegisterCollisionBinderLocatorEntry(
                project, ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, "l"), $"l{mapId.Substring(1)}");
            ERHavokCollisionBuilder.RegisterCollisionBinderLocatorEntry(
                project, ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, "f"), $"f{mapId.Substring(1)}");

            if (!string.IsNullOrEmpty(starterId6) && bundle.StarterPieceStems.Count > 0)
            {
                var stem = $"{mapId}_{starterId6}";
                ERCustomShapeBuilder.RegisterMapPieceEntry(
                    project, ERWorldCreatorConstants.GetMapBndVfsPath(mapId, starterId6), stem);
            }
        }
    }

    private static void AddLocatorEntryIfMissing(FileDictionary dict, string vfsPath, string stem, string extension)
    {
        if (dict == null)
            return;

        var normalized = vfsPath.StartsWith('/') ? vfsPath : "/" + vfsPath;
        if (dict.Entries.Any(e => string.Equals(e.Path, normalized, StringComparison.OrdinalIgnoreCase)))
            return;

        var slash = normalized.LastIndexOf('/');
        dict.Entries.Add(new FileDictionaryEntry
        {
            Archive = "",
            Path = normalized,
            Folder = slash > 0 ? normalized[..slash] : "",
            Filename = stem,
            Extension = extension,
            Validated = true
        });
    }

    private static void EnsureMapBankEntry(ProjectEntry project, string mapId, string msbVfsPath)
    {
        var bank = project.Handler.MapData?.PrimaryBank;
        if (bank == null)
            return;

        if (bank.Maps.Keys.Any(k => string.Equals(k.Filename, mapId, StringComparison.OrdinalIgnoreCase)))
            return;

        var entry = project.Locator.MapFiles.Entries
            .FirstOrDefault(e => string.Equals(e.Filename, mapId, StringComparison.OrdinalIgnoreCase))
            ?? new FileDictionaryEntry
            {
                Archive = "",
                Path = msbVfsPath,
                Folder = "/map/mapstudio",
                Filename = mapId,
                Extension = "msb",
                Validated = true
            };

        bank.Maps[entry] = new MapWrapper(project, entry, bank.TargetFS);
    }

    private static void ApplyMapTileAndFullDisplay(MSBE.Part.DisplayDataStruct display, MSBE.Part.TileLoadConfig tileLoad, string mapId)
    {
        ERWorldCreatorConstants.ApplyDisplayDataMasks(display);

        tileLoad.MapID[0] = 0xFF;
        tileLoad.MapID[1] = 0xFF;
        tileLoad.MapID[2] = 0xFF;
        tileLoad.MapID[3] = 0xFF;
        tileLoad.TileLoadConfig_Unk0C = -1;
        tileLoad.CullingHeightBehavior = -1;
    }

    private static GPARAM.Vector2Field CreateVector2Field(string key, string name, params (int Id, Vector2 Value)[] values) => new()
    {
        Key = key,
        Name = name,
        Unk = 0,
        Capacity = (short)values.Length,
        Values = values.Select(v => new GPARAM.FieldValue<Vector2> { ID = v.Id, TimeOfDay = 0f, Value = v.Value }).ToList()
    };

    private static GPARAM.Vector4Field CreateVector4Field(string key, string name, params (int Id, Vector4 Value)[] values) => new()
    {
        Key = key,
        Name = name,
        Unk = 0,
        Capacity = (short)values.Length,
        Values = values.Select(v => new GPARAM.FieldValue<Vector4> { ID = v.Id, TimeOfDay = 0f, Value = v.Value }).ToList()
    };

    private static GPARAM.FloatField CreateFloatField(string key, string name, params (int Id, float Value)[] values) => new()
    {
        Key = key,
        Name = name,
        Unk = 0,
        Capacity = (short)values.Length,
        Values = values.Select(v => new GPARAM.FieldValue<float> { ID = v.Id, TimeOfDay = 0f, Value = v.Value }).ToList()
    };

    private static GPARAM.IntField CreateIntField(string key, string name, params (int Id, int Value)[] values) => new()
    {
        Key = key,
        Name = name,
        Unk = 0,
        Capacity = (short)values.Length,
        Values = values.Select(v => new GPARAM.FieldValue<int> { ID = v.Id, TimeOfDay = 0f, Value = v.Value }).ToList()
    };

    private static GPARAM.ColorField CreateColorField(string key, string name, params (int Id, Color Value)[] values) => new()
    {
        Key = key,
        Name = name,
        Unk = 0,
        Capacity = (short)values.Length,
        Values = values.Select(v => new GPARAM.FieldValue<Color> { ID = v.Id, TimeOfDay = 0f, Value = v.Value }).ToList()
    };
}
