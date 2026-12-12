using Andre.Formats;
using Havok;
using Havok.Files;
using Havok.Formats.Packfile;
using Havok.hk2018;
using Havok.Shared;
using SoulsFormats;
using StudioCore.Editors.HavokEditor;
using StudioCore.Editors.MapEditor;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone1Tests
{
    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "Smithbox.sln")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }

    [Fact]
    public void MapIds_ValidationExpansionAndConflictChecks_WorkCorrectly()
    {
        Assert.True(ERWorldCreatorConstants.IsValidErMapId("m31_08_00_00"));
        Assert.True(ERWorldCreatorConstants.IsValidErMapId("M60_33_31_00"));
        Assert.False(ERWorldCreatorConstants.IsValidErMapId("m31_08_00"));
        Assert.Equal(31080000, ERWorldCreatorConstants.ToNumericMapId("m31_08_00_00"));

        var overworldOpts = new ERMapScaffoldOptions
        {
            Mode = ERWorldMode.OverworldTileGrid,
            MapId = "m60_33_31_00",
            GridWidth = 2,
            GridDepth = 2
        };

        var tiles = ERMapScaffolder.ExpandTargetMapIds(overworldOpts);
        Assert.Equal(["m60_33_31_00", "m60_34_31_00", "m60_33_32_00", "m60_34_32_00"], tiles);

        var vanilla = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "m60_34_31_00", "m10_00_00_00" };
        var project = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "m60_33_32_00" };
        var report = ERMapScaffolder.CheckMapConflicts(
            ["m31_08_00_00", "m10_00_00_00", "m60_33_32_00", "m60_10_10_00"],
            vanilla,
            project);

        Assert.Equal(ERMapConflictStatus.Clean, report[0].Status);
        Assert.Equal(ERMapConflictStatus.VanillaConflict, report[1].Status);
        Assert.Equal(ERMapConflictStatus.ProjectConflict, report[2].Status);
        Assert.Equal(ERMapConflictStatus.OutOfOverworldBounds, report[3].Status);
    }

    [Fact]
    public void Scaffold_MinimalMsbeWithGrace_RoundTripsWithLayers0x49()
    {
        var spawn = new Vector3(1.5f, 1.0f, -2.5f);
        var gracePos = new Vector3(4.5f, 0.0f, 1.5f);

        var msb = ERMapScaffolder.BuildMinimalMsbe(
            "m31_08_00_00",
            spawn,
            includeSiteOfGrace: true,
            gracePosition: gracePos,
            out var graceIds);

        Assert.Equal(ERWorldCreatorConstants.MsbeLayersVersion, msb.Layers.Version);

        var bytes = msb.Write();
        DCX.Decompress(bytes, out var comp);
        Assert.Equal(ERWorldCreatorConstants.ErDcxType, comp);

        var reloaded = MSBE.Read(bytes);
        Assert.Equal(2, reloaded.Parts.Players.Count);
        Assert.Single(reloaded.Parts.Assets);
        Assert.Single(reloaded.Parts.Enemies);

        // Model.Player must bind past the Enemy c0000 model without shadowing
        Assert.Equal("c0000 {2}", reloaded.Parts.Players[0].ModelName);
        Assert.Equal("c0000_0000", reloaded.Parts.Players[0].Name);
        Assert.Equal("c0000_9001", reloaded.Parts.Players[1].Name);
        Assert.NotEqual(reloaded.Parts.Players[0].InstanceID, reloaded.Parts.Players[1].InstanceID);

        var graceAsset = reloaded.Parts.Assets[0];
        Assert.Equal(ERWorldCreatorConstants.GraceAssetModelName, graceAsset.ModelName);
        Assert.Equal(graceIds.AssetEntityId, graceAsset.EntityID);
        Assert.Equal(0xFFFFFFFFu, graceAsset.DisplayDataStruct.DrawGroups[0]);
        Assert.Equal(0xFFFFFFFFu, graceAsset.DisplayDataStruct.AltDisplayGroupsMask[0]);
        Assert.Equal(0xFFFFFFFFu, graceAsset.DisplayDataStruct.AltDrawGroupsMask[0]);
        Assert.Equal(-1, graceAsset.DisplayDataStruct.UnkC4);
        Assert.Equal(uint.MaxValue, graceAsset.MapStudioLayer);
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, graceAsset.TileLoadConfig.MapID);
        Assert.Equal(-1, graceAsset.TileLoadConfig.CullingHeightBehavior);
        Assert.Equal((byte)0, graceAsset.isUsePartsDrawParamID);
        Assert.Equal(0, graceAsset.PartsDrawParamID);
        Assert.Equal((short)-1, graceAsset.UnkE3C);
        Assert.Equal(-1, graceAsset.DisplayGroupStruct.Condition);
        Assert.Equal((short)-1, graceAsset.DisplayGroupStruct.Unk26);
        Assert.All(graceAsset.DisplayGroupStruct.DispGroups, g => Assert.Equal(0u, g));
        Assert.Equal((byte)255, graceAsset.UnkT12);
        Assert.Equal((short)-1, graceAsset.AssetSfxParamRelativeID);
        Assert.Equal((short)-1, graceAsset.UnkT1E);
        Assert.Equal(-1, graceAsset.UnkModelMaskAndAnimID);
        Assert.Equal(-1, graceAsset.UnkT5C);
        Assert.Equal(-1, graceAsset.UnkT60);
        Assert.Equal(-1, graceAsset.UnkT64);

        var graceEnemy = reloaded.Parts.Enemies[0];
        Assert.Equal(ERWorldCreatorConstants.GraceEnemyNpcParamId, graceEnemy.NPCParamID);
        Assert.Equal(graceIds.EnemyEntityId, graceEnemy.EntityID);
        Assert.Equal("c0000_9000", graceEnemy.Name);
        Assert.Equal("c0000", graceEnemy.ModelName);
        Assert.Equal(uint.MaxValue, graceEnemy.MapStudioLayer);
        Assert.NotEqual(graceEnemy.InstanceID, reloaded.Parts.Players[0].InstanceID);
        Assert.NotEqual(graceEnemy.InstanceID, reloaded.Parts.Players[1].InstanceID);
    }

    [Fact]
    public void Scaffold_GparamBtlEmevdAndLoadList_RoundTripInErFormats()
    {
        // GPARAM V5
        var gparam = ERMapScaffolder.BuildBaselineGparam();
        var gparamBytes = gparam.Write();
        var reloadedGparam = GPARAM.Read(gparamBytes);
        Assert.Equal(GPARAM.GparamVersion.V5, reloadedGparam.Version);
        Assert.True(reloadedGparam.Params.Count >= 3);

        // BTL V18
        var btl = ERMapScaffolder.BuildEmptyBtl();
        var btlBytes = btl.Write();
        var reloadedBtl = BTL.Read(btlBytes);
        Assert.Equal(18, reloadedBtl.Version);
        Assert.Equal(0xE8, reloadedBtl.LightSize);
        Assert.Empty(reloadedBtl.Lights);

        // EMEVD Game.Sekiro + 2009[03] RegisterBonfire
        var ids = ERWorldCreatorConstants.DeriveGraceEntityIds("m31_08_00_00");
        var emevd = ERMapScaffolder.BuildStarterEmevd(true, ids.EventFlagId, ids.AssetEntityId);
        var emevdBytes = emevd.Write();
        var reloadedEmevd = EMEVD.Read(emevdBytes);
        Assert.Equal(EMEVD.Game.Sekiro, reloadedEmevd.Format);
        var ev0 = Assert.Single(reloadedEmevd.Events);
        var ins = Assert.Single(ev0.Instructions);
        Assert.Equal(2009, ins.Bank);
        Assert.Equal(3, ins.ID);
        Assert.Equal(24, ins.ArgData.Length);
        Assert.Equal((int)ids.EventFlagId, BitConverter.ToInt32(ins.ArgData, 0));
        Assert.Equal((int)ids.AssetEntityId, BitConverter.ToInt32(ins.ArgData, 4));
        Assert.Equal(5, BitConverter.ToInt32(ins.ArgData, 20));

        // LoadList
        var llBytes = ERMapScaffolder.AppendToWorldLoadList(null, ["m31_08_00_00", "m60_33_31_00"]);
        var llRaw = DCX.Decompress(llBytes).ToArray();
        var ll = LoadList.Read(llRaw);
        Assert.Contains(ll.Lines, l => l.Path == "map:/MapStudio/m31_08_00_00.msb");
        Assert.Contains(ll.Lines, l => l.Path == "map:/MapStudio/m60_33_31_00.msb");

        // EventFlagAllocList (CSV: index,mapId,0)
        var allocBytes = ERMapScaffolder.AppendToEventFlagAllocList(null, ["m31_08_00_00"]);
        var allocRaw = DCX.Decompress(allocBytes).ToArray();
        var allocText = Encoding.UTF8.GetString(allocRaw);
        Assert.Contains("128,m31_08_00_00,0", allocText);
    }

    [Fact]
    public void Registration_ParamsAndPlaceNameFmg_UpdateCleanlyOnBundledErRegulation()
    {
        var root = FindRepoRoot();
        var regPath = Path.Combine(root, "src", "Smithbox.Data", "Assets", "PARAM", "ER", "Regulations", "1.17.3 (11730034)", "regulation.bin");
        var defsDir = Path.Combine(root, "src", "Smithbox.Data", "Assets", "PARAM", "ER", "Defs");

        Assert.True(File.Exists(regPath), $"Bundled ER regulation not found at {regPath}");

        using BND4 bnd = SFUtil.DecryptERRegulation(regPath);
        var targetNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MapDefaultInfoParam"] = "MapDefaultInfoParam.xml",
            ["BonfireWarpParam"] = "BonfireWarpParam.xml",
            ["WorldMapPointParam"] = "WorldMapPointParam.xml",
            ["WorldMapLegacyConvParam"] = "WorldMapLegacyConvParam.xml",
            ["GparamRefSettings"] = "GparamRefSettingsParam.xml"
        };

        var loadedParams = new Dictionary<string, Param>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in bnd.Files)
        {
            var paramName = Path.GetFileNameWithoutExtension(file.Name.Replace('\\', Path.DirectorySeparatorChar));
            if (!targetNames.TryGetValue(paramName, out var defFile))
                continue;

            var p = Param.ReadIgnoreCompression(file.Bytes);
            var def = PARAMDEF.XmlDeserialize(Path.Combine(defsDir, defFile));
            p.ApplyParamdef(def);
            loadedParams[paramName] = p;
        }

        Assert.Equal(5, loadedParams.Count);

        var req = ERMapRegistrationRequest.FromMapId(
            "m31_08_00_00",
            "Sunken Forge",
            "Sunken Forge Grace",
            new Vector3(3f, 0f, 3f));
        req.GparamRedirectMapId = 31000000;

        var res = ERMapRegistrationService.RegisterParams(loadedParams, req);
        Assert.True(res.Success, res.Error);
        Assert.Contains("MapDefaultInfoParam[31080000]", res.UpdatedParams);
        Assert.Contains($"BonfireWarpParam[{req.BonfireWarpRowId}]", res.UpdatedParams);
        Assert.Contains($"WorldMapPointParam[{req.BonfireWarpRowId}]", res.UpdatedParams);
        Assert.Contains("WorldMapLegacyConvParam[310800]", res.UpdatedParams);
        Assert.Contains("GparamRefSettings[31080000]", res.UpdatedParams);

        // Verify written param bytes reload with new rows intact
        var reloadedDefault = Param.ReadIgnoreCompression(loadedParams["MapDefaultInfoParam"].Write());
        reloadedDefault.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(defsDir, "MapDefaultInfoParam.xml")));
        Assert.Contains(reloadedDefault.Rows, r => r.ID == 31080000);

        var reloadedBonfire = Param.ReadIgnoreCompression(loadedParams["BonfireWarpParam"].Write());
        reloadedBonfire.ApplyParamdef(PARAMDEF.XmlDeserialize(Path.Combine(defsDir, "BonfireWarpParam.xml")));
        var bfRow = Assert.Single(reloadedBonfire.Rows, r => r.ID == req.BonfireWarpRowId);
        Assert.Equal(req.GraceAssetEntityId, Convert.ToUInt32(bfRow["bonfireEntityId"]!.Value.Value));
        Assert.Equal(req.GraceTextId, Convert.ToInt32(bfRow["textId1"]!.Value.Value));

        // FMG PlaceName round-trip inside synthetic item_dlc02.msgbnd.dcx
        var fmg19 = new FMG(FMG.FMGVersion.DarkSouls3) { BigEndian = false };
        var fmg429 = new FMG(FMG.FMGVersion.DarkSouls3) { BigEndian = false };
        var msgBnd = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };
        msgBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 19, @"N:\GR\data\Msg\engus\PlaceName.fmg", fmg19.Write()));
        msgBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 429, @"N:\GR\data\Msg\engus\PlaceName_dlc02.fmg", fmg429.Write()));

        var updatedMsgBytes = ERMapRegistrationService.UpdatePlaceNameBinder(
            msgBnd.Write(),
            [(req.LocationTextId, req.DisplayName), (req.GraceTextId, req.GraceName)]);

        using var reloadedMsgBnd = BND4.Read(updatedMsgBytes);
        foreach (var f in reloadedMsgBnd.Files)
        {
            var reloadedFmg = FMG.Read(f.Bytes);
            Assert.Equal("Sunken Forge", reloadedFmg[req.LocationTextId]);
            Assert.Equal("Sunken Forge Grace", reloadedFmg[req.GraceTextId]);
        }
    }

    [Theory]
    [InlineData(ERShapeType.BoxFloor)]
    [InlineData(ERShapeType.Wall)]
    [InlineData(ERShapeType.CylinderPillar)]
    [InlineData(ERShapeType.Ramp)]
    [InlineData(ERShapeType.Archway)]
    [InlineData(ERShapeType.StairsStraight)]
    [InlineData(ERShapeType.StairsSpiral)]
    [InlineData(ERShapeType.TerrainPatch)]
    public void CustomShapes_AllTypes_BuildValidErFlver2AndPackRoundTrips(ERShapeType shapeType)
    {
        var spec = new ERCustomShapeSpec
        {
            Type = shapeType,
            Width = 14f,
            Height = 4f,
            Depth = 14f,
            BevelSize = shapeType == ERShapeType.BoxFloor ? 0.25f : 0f,
            Segments = 12,
            StairSteps = 8,
            TerrainSegmentsX = 16,
            TerrainSegmentsZ = 16,
            NoiseAmplitude = 2.0f,
            MatbinPath = ERWorldCreatorConstants.DefaultMatbinPath
        };
        if (shapeType == ERShapeType.TerrainPatch)
        {
            spec.BrushStrokes.Add(new ERTerrainBrushStroke { CenterXZ = new(0, 0), Radius = 4f, Strength = 1.5f, Mode = ERTerrainBrushMode.Raise });
            spec.BrushStrokes.Add(new ERTerrainBrushStroke { CenterXZ = new(3, -3), Radius = 3f, Strength = 1.0f, Mode = ERTerrainBrushMode.Flatten, TargetHeight = 0.5f });
            spec.BrushStrokes.Add(new ERTerrainBrushStroke { CenterXZ = new(0, 0), Radius = 5f, Strength = 0.5f, Mode = ERTerrainBrushMode.Smooth });
        }

        var stem = "m31_08_00_00_000100";
        var flver = ERCustomShapeBuilder.BuildFlver2(stem, spec);
        Assert.Equal(ERWorldCreatorConstants.ErFlverVersion, flver.Header.Version);
        Assert.NotNull(flver.Skeletons);
        Assert.Single(flver.Meshes);
        Assert.True(flver.Meshes[0].Vertices.Count >= 12);

        // Verify LH CCW outward winding against vertex normals and single vanilla-matching base FaceSet
        var mesh = flver.Meshes[0];
        Assert.Single(mesh.FaceSets);
        Assert.Equal(FLVER2.FaceSet.FSFlags.None, mesh.FaceSets[0].Flags);
        var indices = mesh.FaceSets[0].Indices;
        Assert.True(indices.Count >= 12 && indices.Count % 3 == 0);
        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            var va = mesh.Vertices[indices[i]];
            var vb = mesh.Vertices[indices[i + 1]];
            var vc = mesh.Vertices[indices[i + 2]];
            var cross = Vector3.Cross(vc.Position - va.Position, vb.Position - va.Position);
            Assert.True(cross.LengthSquared() > 1e-8f, $"Degenerate triangle in {shapeType}");
            Assert.True(Vector3.Dot(cross, va.Normal) >= -1e-4f, $"Inverted winding in {shapeType}");
        }

        // Round-trip FLVER2 0x2001A + .mapbnd.dcx
        var flverBytes = flver.Write(DCX.Type.None);
        var reloadedFlver = FLVER2.Read(flverBytes);
        Assert.Equal(ERWorldCreatorConstants.ErFlverVersion, reloadedFlver.Header.Version);
        Assert.Equal(0, reloadedFlver.Header.Unk4C);
        Assert.Equal((byte)2, reloadedFlver.Header.Unk5D);
        Assert.Equal(4, reloadedFlver.Header.Unk68);
        Assert.Single(reloadedFlver.GXLists);
        Assert.Equal(0, reloadedFlver.Materials[0].GXIndex);
        Assert.Equal(28, reloadedFlver.BufferLayouts[0].Size);
        Assert.Equal(stem, reloadedFlver.Nodes[0].Name);
        Assert.Equal(ERWorldCreatorConstants.DefaultMatbinPath, reloadedFlver.Materials[0].MTD);
        Assert.Contains(reloadedFlver.Materials[0].Textures, t => t.Path.EndsWith(ERWorldCreatorConstants.DefaultDiffuseTexture, StringComparison.OrdinalIgnoreCase));

        var mapBndBytes = ERCustomShapeBuilder.PackMapBnd("m31_08_00_00", "000100", flver);
        using var reloadedBnd = BND4.Read(mapBndBytes);
        Assert.Single(reloadedBnd.Files);
        Assert.Equal($@"N:\GR\data\INTERROOT_win64\map\m31_08_00_00\{stem}\Model\{stem}.flver", reloadedBnd.Files[0].Name);

        var embeddedBytes = ERCustomShapeBuilder.PackMapBnd("m31_08_00_00", "000100", flver, [0x54, 0x50, 0x46, 0x00], "aet210_023.tpf");
        using var reloadedEmbeddedBnd = BND4.Read(embeddedBytes);
        Assert.Equal(2, reloadedEmbeddedBnd.Files.Count);
        Assert.Equal($@"N:\GR\data\INTERROOT_win64\map\m31_08_00_00\{stem}\Model\aet210_023.tpf", reloadedEmbeddedBnd.Files[1].Name);

        // Also verify custom AEG .geombnd.dcx packing
        var aegBytes = ERCustomShapeBuilder.PackCustomAegGeomBnd("aeg900_001", flver);
        using var reloadedAeg = BND4.Read(aegBytes);
        Assert.Single(reloadedAeg.Files);
    }

    [Fact]
    public void Havok2018Collision_AllSurfaceMaterialsAndMultiSectionTerrain_ValidateCleanly()
    {
        var terrainSpec = new ERCustomShapeSpec
        {
            Type = ERShapeType.TerrainPatch,
            Width = 40f,
            Height = 4f,
            Depth = 40f,
            TerrainSegmentsX = 20,
            TerrainSegmentsZ = 20,
            NoiseAmplitude = 3.0f,
            TerrainThickness = 2.0f
        };

        var flver = ERCustomShapeBuilder.BuildFlver2("m31_08_00_00_000100", terrainSpec);
        var extracted = ERHavokCollisionBuilder.ExtractFromFlver2(flver, Matrix4x4.Identity, defaultMaterialId: 2, flipWinding: true);
        Assert.True(extracted.TriangleCount >= 800);

        // Test multi-material assignment across surface presets (Stone, Grass, Wood, Water, Killplane)
        var presets = new uint[] { 2, 5, 4, 21, 0 };
        for (int t = 0; t < extracted.TriangleMaterials.Count; t++)
            extracted.TriangleMaterials[t] = presets[t % presets.Length];

        var doc = ERHavokCollisionBuilder.BuildStandaloneErDocument(
            extracted.Vertices, extracted.Indices, extracted.TriangleMaterials, "h000100", defaultMaterialId: 2);

        var report = ERHavokCollisionValidator.ValidateDocument(doc, "h31_08_00_00_000100.hkx.dcx", extracted.TriangleCount);
        Assert.True(report.IsValid, string.Join(" | ", report.Errors));
        Assert.True(report.SectionCount > 1, "Expected 800+ triangle terrain to split across multiple compressed mesh sections.");
        Assert.Equal(extracted.TriangleCount, report.DecodedTriangles);
        Assert.Contains(2u, report.HitMaterialIds);
        Assert.Contains(5u, report.HitMaterialIds);
        Assert.Contains(21u, report.HitMaterialIds);

        // Verify strict Havok 2018 TAG0 sniff
        var rawHkx = HavokFile.Write(doc);
        var info = HavokFile.Sniff(rawHkx);
        Assert.Equal(HavokContainer.Tagfile, info.Container);
        Assert.Equal(HavokSdk.Hk2018, info.Sdk);

        // Verify BXF4 h*/l* binder round-trip
        var (bhd, bdt) = ERMapScaffolder.BuildCollisionBinder((@"m31_08_00_00\h31_08_00_00_000100.hkx.dcx", rawHkx));
        using var bxf = BXF4.Read(bhd, bdt);
        var entry = Assert.Single(bxf.Files);
        Assert.StartsWith(@"m31_08_00_00\", entry.Name);
        var entryDoc = HavokFile.Read(DCX.Decompress(entry.Bytes).ToArray(), HavokProfile.ER);
        Assert.IsType<hkRootLevelContainer>(entryDoc.Root);
    }

    [Fact]
    public void HavokValidator_RejectsDs3Havok2014Packfile()
    {
        // Guardrail check: DS3 hk2014 packfile must never pass ER Havok 2018 validator
        var ds3Shape = HavokCompressedMeshGenerator_hk2014.BuildCompressedMeshShape(
            [new(0, 0, 0), new(1, 0, 0), new(0, 0, 1)],
            [0, 1, 2],
            [1u],
            1u,
            HavokCompressedMeshGenerator_hk2014.Variant.DS3);
        var ds3Root = StudioCore.Editors.MapEditor.DS3Creator.DS3CollisionBuilder.BuildRootContainer(ds3Shape, "h000100");
        var ds3Bytes = new HavokPackfileSerializer(HavokFile.ClassSetFor(HavokProfile.DS3)).Write(ds3Root);
        var ds3Doc = HavokFile.Read(ds3Bytes, HavokProfile.DS3);

        var report = ERHavokCollisionValidator.ValidateDocument(ds3Doc, "bad_ds3_in_er.hkx.dcx");
        Assert.False(report.IsValid);
        Assert.Contains(report.Errors, e => e.Contains("Hk2018", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Scaffold_FullWorldBundles_LegacyAndOverworldGrid_PassAllRoundTrips()
    {
        // 1. Legacy Dungeon bundle
        var legacyOpts = new ERMapScaffoldOptions
        {
            Mode = ERWorldMode.LegacyDungeon,
            MapId = "m31_08_00_00",
            IncludeSiteOfGrace = true,
            IncludeStarterFloor = true,
            StarterFloorSize = new(32f, 1f, 32f)
        };
        var legacyBundle = ERMapScaffolder.BuildWorldBundle(legacyOpts);
        Assert.Single(legacyBundle.TileMapIds);
        Assert.Equal(2, legacyBundle.ValidationReports.Count);
        Assert.All(legacyBundle.ValidationReports, r => Assert.True(r.IsValid, string.Join(" | ", r.Errors)));
        Assert.Contains(legacyBundle.Files, f => f.VfsPath == "/map/mapstudio/m31_08_00_00.msb.dcx");
        Assert.Contains(legacyBundle.Files, f => f.VfsPath == "/event/m31_08_00_00.emevd.dcx");
        Assert.Contains(legacyBundle.Files, f => f.VfsPath == "/param/drawparam/m31_08_0000.gparam.dcx");
        Assert.Contains(legacyBundle.Files, f => f.VfsPath == "/map/m31/m31_08_00_00/h31_08_00_00.hkxbhd");
        Assert.Contains(legacyBundle.Files, f => f.VfsPath == "/map/m31/m31_08_00_00/f31_08_00_00.hkxbhd");
        Assert.Contains(legacyBundle.Files, f => f.VfsPath == "/map/m31/m31_08_00_00/f31_08_00_00.hkxbdt");

        var legacyMsbFile = legacyBundle.Files.Single(f => f.VfsPath == "/map/mapstudio/m31_08_00_00.msb.dcx");
        var legacyMsb = MSBE.Read(legacyMsbFile.Bytes);
        Assert.Equal("h000100_0000", legacyMsb.Parts.Enemies[0].CollisionPartName);
        Assert.Equal(uint.MaxValue, legacyMsb.Parts.MapPieces[0].MapStudioLayer);
        Assert.Equal((byte)1, legacyMsb.Parts.MapPieces[0].isUsePartsDrawParamID);
        Assert.Equal(2046, legacyMsb.Parts.MapPieces[0].PartsDrawParamID);
        Assert.Equal((byte)0, legacyMsb.Parts.MapPieces[0].OverrideShadowOnly);
        Assert.Equal((byte)0, legacyMsb.Parts.MapPieces[0].IsShadowOnly);
        Assert.Equal((short)-1, legacyMsb.Parts.MapPieces[0].UnkE3C);
        Assert.Equal(0xFFFFFFFFu, legacyMsb.Parts.MapPieces[0].DisplayDataStruct.AltDisplayGroupsMask[0]);
        Assert.Equal(0xFFFFFFFFu, legacyMsb.Parts.MapPieces[0].DisplayDataStruct.AltDrawGroupsMask[0]);
        Assert.Equal(uint.MaxValue, legacyMsb.Parts.Collisions[0].MapStudioLayer);
        Assert.Equal(0, legacyMsb.Parts.Collisions[0].PartsDrawParamID);
        Assert.Equal((short)-1, legacyMsb.Parts.Collisions[0].UnkE3C);
        Assert.Equal(0xFFFFFFFFu, legacyMsb.Parts.Collisions[0].DisplayDataStruct.AltDisplayGroupsMask[0]);
        Assert.Equal(0xFFFFFFFFu, legacyMsb.Parts.Collisions[0].DisplayDataStruct.AltDrawGroupsMask[0]);
        Assert.Equal(1, legacyMsb.Parts.Collisions[0].DisplayGroupStruct.Condition);
        Assert.Equal((short)-1, legacyMsb.Parts.Collisions[0].DisplayGroupStruct.Unk26);
        Assert.All(legacyMsb.Parts.Collisions[0].DisplayGroupStruct.DispGroups, g => Assert.Equal(0u, g));
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, legacyMsb.Parts.MapPieces[0].TileLoadConfig.MapID);
        Assert.Equal(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, legacyMsb.Parts.Collisions[0].TileLoadConfig.MapID);
        Assert.Equal((byte)255, legacyMsb.Parts.Collisions[0].OutdoorIndoorType);

        var hBhd = legacyBundle.Files.Single(f => f.VfsPath == "/map/m31/m31_08_00_00/h31_08_00_00.hkxbhd").Bytes;
        var hBdt = legacyBundle.Files.Single(f => f.VfsPath == "/map/m31/m31_08_00_00/h31_08_00_00.hkxbdt").Bytes;
        using var legacyHBxf = BXF4.Read(hBhd, hBdt);
        Assert.StartsWith(@"m31_08_00_00\", Assert.Single(legacyHBxf.Files).Name);

        // 2. Overworld 2x2 Tile Grid bundle
        var overworldOpts = new ERMapScaffoldOptions
        {
            Mode = ERWorldMode.OverworldTileGrid,
            MapId = "m60_33_31_00",
            GridWidth = 2,
            GridDepth = 2,
            IncludeSiteOfGrace = true,
            IncludeStarterFloor = true
        };
        var overworldBundle = ERMapScaffolder.BuildWorldBundle(overworldOpts);
        Assert.Equal(4, overworldBundle.TileMapIds.Count);
        Assert.Equal(8, overworldBundle.ValidationReports.Count);
        Assert.All(overworldBundle.ValidationReports, r => Assert.True(r.IsValid, string.Join(" | ", r.Errors)));
        Assert.Contains(overworldBundle.Files, f => f.VfsPath == "/param/drawparam/m60_00_0000.gparam.dcx");
        Assert.Contains(overworldBundle.Files, f => f.VfsPath == "/map/mapstudio/m60_34_32_00.msb.dcx");
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetVersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SyncDirectoryWDelegate(
        [MarshalAs(UnmanagedType.LPWStr)] string modRoot,
        out int outDiscoveredCount);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MergeWorldLoadListDelegate(
        byte[] inData,
        int inSize,
        [MarshalAs(UnmanagedType.LPStr)] string mapIdsCsv,
        byte[] outBuf,
        int outCapacity,
        out int outSize);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MergeEventFlagAllocListDelegate(
        byte[] inData,
        int inSize,
        [MarshalAs(UnmanagedType.LPStr)] string mapIdsCsv,
        int isOpenMap,
        byte[] outBuf,
        int outCapacity,
        out int outSize);

    [Fact]
    public void ERMapMounterDll_PInvoke_MergesLoadListEventFlagsAndSyncsTempModDir()
    {
        var dllPath = ERMapMounterDeployer.FindCompiledDllPath();
        Assert.NotNull(dllPath);
        Assert.True(File.Exists(dllPath), $"Expected compiled native DLL at {dllPath}");

        nint handle = NativeLibrary.Load(dllPath!);
        try
        {
            var getVersion = Marshal.GetDelegateForFunctionPointer<GetVersionDelegate>(
                NativeLibrary.GetExport(handle, "ERMapMounter_GetVersion"));
            var syncDirectoryW = Marshal.GetDelegateForFunctionPointer<SyncDirectoryWDelegate>(
                NativeLibrary.GetExport(handle, "ERMapMounter_SyncDirectoryW"));
            var mergeLoadList = Marshal.GetDelegateForFunctionPointer<MergeWorldLoadListDelegate>(
                NativeLibrary.GetExport(handle, "ERMapMounter_MergeWorldLoadList"));
            var mergeEventFlags = Marshal.GetDelegateForFunctionPointer<MergeEventFlagAllocListDelegate>(
                NativeLibrary.GetExport(handle, "ERMapMounter_MergeEventFlagAllocList"));

            Assert.Equal(100, getVersion());

            // 1. WorldLoadList DCX merge (also normalizes stale lowercase map:/mapstudio/ entries)
            var baselineList = new LoadList();
            baselineList.Lines.Add(new LoadListLine("map:/MapStudio/m10_00_00_00.msb"));
            baselineList.Lines.Add(new LoadListLine("map:/mapstudio/m01_00_00_00.msb"));
            var inLoadListDcx = DCX.Compress(baselineList.Write(), ERWorldCreatorConstants.ErDcxType);

            var outBuf = new byte[64 * 1024];
            int rc = mergeLoadList(inLoadListDcx, inLoadListDcx.Length, "m31_08_00_00,m10_00_00_00,m01_00_00_00", outBuf, outBuf.Length, out int outSize);
            Assert.Equal(1, rc);
            Assert.True(outSize > 0);

            var mergedLoadListRaw = DCX.Decompress(outBuf.AsSpan(0, outSize).ToArray()).ToArray();
            var mergedList = LoadList.Read(mergedLoadListRaw);
            Assert.Equal(1, mergedList.Lines.Count(l => string.Equals(l.Path, "map:/MapStudio/m10_00_00_00.msb", StringComparison.OrdinalIgnoreCase)));
            Assert.Equal(1, mergedList.Lines.Count(l => string.Equals(l.Path, "map:/MapStudio/m01_00_00_00.msb", StringComparison.Ordinal)));
            Assert.Contains(mergedList.Lines, l => l.Path == "map:/MapStudio/m31_08_00_00.msb");

            // 2. EventFlagAllocList DCX merge (legacy + openmap separation)
            var inAllocDcx = DCX.Compress(Encoding.UTF8.GetBytes("127,m10_00_00_00,0\r\n"), ERWorldCreatorConstants.ErDcxType);
            rc = mergeEventFlags(inAllocDcx, inAllocDcx.Length, "m31_08_00_00,m60_33_31_00", 0, outBuf, outBuf.Length, out outSize);
            Assert.Equal(1, rc);
            var allocText = Encoding.UTF8.GetString(DCX.Decompress(outBuf.AsSpan(0, outSize).ToArray()).ToArray());
            Assert.Contains("128,m31_08_00_00,0", allocText);
            Assert.DoesNotContain("m60_33_31_00", allocText);

            // 3. Deploy + SyncDirectoryW against a scratch mod directory (no deletes, fixed reusable folder)
            var tempModRoot = Path.Combine(Path.GetTempPath(), "SmithboxERMapMounterTest");
            var mapStudioDir = Path.Combine(tempModRoot, "map", "mapstudio");
            Directory.CreateDirectory(mapStudioDir);
            File.WriteAllBytes(Path.Combine(mapStudioDir, "m31_08_00_00.msb.dcx"), [0x44, 0x43, 0x58]);

            var deployRes = ERMapMounterDeployer.DeployToDirectory(tempModRoot, ["m31_08_00_00"]);
            Assert.True(deployRes.Success, deployRes.Error);
            Assert.True(File.Exists(deployRes.DllPath));
            Assert.True(File.Exists(deployRes.IniPath));
            Assert.Contains("ModRoot=..", File.ReadAllText(deployRes.IniPath));

            rc = syncDirectoryW(tempModRoot, out int discoveredCount);
            Assert.Equal(1, rc);
            Assert.True(discoveredCount >= 1);

            var cachedLoadListPath = Path.Combine(
                tempModRoot, ".ermapmounter_cache", "map", "worldmsblist_dlc02.worldloadlistlist.dcx");
            Assert.True(File.Exists(cachedLoadListPath), $"Expected synced cache at {cachedLoadListPath}");
            var cachedRaw = DCX.Decompress(File.ReadAllBytes(cachedLoadListPath)).ToArray();
            var cachedParsed = LoadList.Read(cachedRaw);
            Assert.Contains(cachedParsed.Lines, l => l.Path == "map:/MapStudio/m31_08_00_00.msb");
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    [Fact]
    public void ScaleHavokCollisionDocument_ExpandsBoundingBoxByNonUniformScaleAndValidates()
    {
        var boxVertices = new List<Vector3>
        {
            new(-32f, -1f, -32f), new(32f, -1f, -32f), new(32f, 0f, -32f), new(-32f, 0f, -32f),
            new(-32f, -1f,  32f), new(32f, -1f,  32f), new(32f, 0f,  32f), new(-32f, 0f,  32f)
        };
        var boxIndices = new List<int>
        {
            // top (y=0) and bottom (y=-1) and 4 sides
            3, 2, 6,  3, 6, 7,
            0, 5, 1,  0, 4, 5,
            0, 1, 2,  0, 2, 3,
            4, 6, 5,  4, 7, 6,
            0, 3, 7,  0, 7, 4,
            1, 5, 6,  1, 6, 2
        };
        var mats = Enumerable.Repeat(ERWorldCreatorConstants.DefaultWalkableMaterialId, boxIndices.Count / 3).ToList();

        var sourceDoc = ERHavokCollisionBuilder.BuildStandaloneErDocument(boxVertices, boxIndices, mats, "h000100");
        var scale = new Vector3(7.73f, 1.0f, 8.16f);
        Assert.True(ERHavokCollisionBuilder.HasNonUnitScale(scale));
        Assert.False(ERHavokCollisionBuilder.HasNonUnitScale(Vector3.One));

        var scaledDoc = ERHavokCollisionBuilder.ScaleHavokCollisionDocument(sourceDoc, scale, "h000100");
        var submeshes = CollisionGeometry.Submeshes(scaledDoc.Objects);
        Assert.NotEmpty(submeshes);

        var pts = submeshes.SelectMany(m => m).ToArray();
        int triCount = pts.Length / 3;
        var report = ERHavokCollisionValidator.ValidateDocument(scaledDoc, "h01_00_00_00_000100.hkx.dcx", triCount);
        Assert.True(report.IsValid, string.Join("; ", report.Errors));

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var p in pts)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }

        Assert.InRange(min.X, -247.5f, -247.2f);
        Assert.InRange(max.X, 247.2f, 247.5f);
        Assert.InRange(min.Y, -1.05f, -0.95f);
        Assert.InRange(max.Y, -0.05f, 0.05f);
        Assert.InRange(min.Z, -261.3f, -261.0f);
        Assert.InRange(max.Z, 261.0f, 261.3f);
    }
}
