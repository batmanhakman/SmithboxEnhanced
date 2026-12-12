using Andre.Formats;
using Andre.IO.VFS;
using Havok;
using Havok.Files;
using Havok.Formats.Packfile;
using Havok.Formats.Tagfile;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public partial class ERMilestone5Tests
{
    internal static PARAMDEF RequiredDef(string name)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "Smithbox.Data", "Assets", "PARAM", "ER", "Defs", name));
        Assert.True(File.Exists(path), $"Missing required ER ParamDef '{name}' at '{path}'. Restore the checked-in Smithbox.Data fixtures.");
        return PARAMDEF.XmlDeserialize(path);
    }

    [Fact]
    public void RequiredDef_ReportsMissingFilenameAndSearchPath()
    {
        var error = Assert.Throws<Xunit.Sdk.TrueException>(() => RequiredDef("MissingFixture.xml"));
        Assert.Contains("MissingFixture.xml", error.Message);
        Assert.Contains(Path.Combine("Smithbox.Data", "Assets", "PARAM", "ER", "Defs"), error.Message);
    }

    [Fact]
    public void SourceIndexer_ScansUnpackedDs3AndNightreignDirectories()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "SmithboxM5Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var ds3Dir = Path.Combine(tempRoot, "DS3");
            Directory.CreateDirectory(Path.Combine(ds3Dir, "chr"));
            Directory.CreateDirectory(Path.Combine(ds3Dir, "obj"));
            Directory.CreateDirectory(Path.Combine(ds3Dir, "map", "m30_00_00_00"));
            File.WriteAllBytes(Path.Combine(ds3Dir, "chr", "c1280.chrbnd.dcx"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(ds3Dir, "chr", "c1280.anibnd.dcx"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(ds3Dir, "obj", "o300100.objbnd.dcx"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(ds3Dir, "map", "m30_00_00_00", "m30_00_00_00_000100.mapbnd.dcx"), [1, 2, 3]);

            var ds3Res = ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.DS3, ds3Dir);
            Assert.True(ds3Res.Success, ds3Res.Error);
            Assert.Equal(1, ds3Res.CharacterCount);
            Assert.Equal(1, ds3Res.PropCount);
            Assert.Equal(1, ds3Res.MapPieceCount);
            Assert.Contains(ds3Res.Candidates, c => c.Id == "c1280" && c.RelatedVfsPaths.Contains("/chr/c1280.anibnd.dcx"));

            var nrDir = Path.Combine(tempRoot, "NR");
            Directory.CreateDirectory(Path.Combine(nrDir, "chr"));
            Directory.CreateDirectory(Path.Combine(nrDir, "asset", "aeg", "aeg210"));
            File.WriteAllBytes(Path.Combine(nrDir, "chr", "c2120.chrbnd.dcx"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(nrDir, "asset", "aeg", "aeg210", "aeg210_050.geombnd.dcx"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(nrDir, "asset", "aeg", "aeg210", "aeg210_050_h.geomhkxbnd.dcx"), [1, 2, 3]);

            var nrRes = ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.Nightreign, nrDir);
            Assert.True(nrRes.Success, nrRes.Error);
            Assert.Equal(1, nrRes.CharacterCount);
            Assert.Equal(1, nrRes.PropCount);
            Assert.Contains(nrRes.Candidates, c => c.Id == "aeg210_050" && c.RelatedVfsPaths.Contains("/asset/aeg/aeg210/aeg210_050_h.geomhkxbnd.dcx"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void FlverAndMaterialConverter_UpgradesDs3FlverRemapsMtdAndBakesCollisionAeg()
    {
        // Build a synthetic DS3 FLVER2 (0x20014, no SkeletonSet, DS3 .mtd & g_DiffuseTexture)
        var ds3Flver = new FLVER2();
        ds3Flver.Header.Version = 0x20014;
        ds3Flver.Header.Unicode = true;
        ds3Flver.Nodes.Add(new FLVER.Node { Name = "Root", Flags = FLVER.Node.NodeFlags.Bone });

        var layout = new FLVER2.BufferLayout
        {
            new(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Tangent, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices, 0),
            new(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights, 0),
            new(FLVER.LayoutType.Short2, FLVER.LayoutSemantic.UV, 0)
        };
        ds3Flver.BufferLayouts.Add(layout);

        var mat = new FLVER2.Material("stone_mat", @"N:\FDP\data\Model\map\m30\mtd\M[AMSN]_stone.mtd", 0);
        mat.Textures.Add(new FLVER2.Texture("g_DiffuseTexture", @"N:\FDP\data\Model\tex\m30_stone_a.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        mat.Textures.Add(new FLVER2.Texture("g_BumpmapTexture", @"N:\FDP\data\Model\tex\m30_stone_n.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        ds3Flver.Materials.Add(mat);

        var mesh = new FLVER2.Mesh
        {
            MaterialIndex = 0,
            NodeIndex = 0,
            UseBoneWeights = false
        };
        mesh.VertexBuffers.Add(new FLVER2.VertexBuffer(0));
        var v0 = new FLVER.Vertex(1, 1, 0) { Position = new(-2, 0, -2), Normal = Vector3.UnitY };
        v0.UVs.Add(new(0, 0, 0));
        v0.Tangents.Add(new(1, 0, 0, 1));
        var v1 = new FLVER.Vertex(1, 1, 0) { Position = new(2, 0, -2), Normal = Vector3.UnitY };
        v1.UVs.Add(new(1, 0, 0));
        v1.Tangents.Add(new(1, 0, 0, 1));
        var v2 = new FLVER.Vertex(1, 1, 0) { Position = new(0, 0, 2), Normal = Vector3.UnitY };
        v2.UVs.Add(new(0.5f, 1, 0));
        v2.Tangents.Add(new(1, 0, 0, 1));
        mesh.Vertices.AddRange([v0, v1, v2]);
        mesh.FaceSets.Add(new FLVER2.FaceSet { Indices = [0, 1, 2], CullBackfaces = true });
        ds3Flver.Meshes.Add(mesh);

        // Convert to ER FLVER2
        var erFlver = ERCrossGameFlverMaterialConverter.ConvertFlverToEldenRing(
            ds3Flver, ERPortSourceGame.DS3, isSkinnedCharacter: false, out var notes);
        int remapped = ERCrossGameFlverMaterialConverter.RemapMaterialsToEldenRing(
            erFlver, ERPortSourceGame.DS3, isCharacter: false, null, notes);

        Assert.Equal(ERWorldCreatorConstants.ErFlverVersion, erFlver.Header.Version);
        Assert.NotNull(erFlver.Skeletons);
        Assert.Single(erFlver.Skeletons.BaseSkeleton);
        Assert.Equal(1, remapped);
        Assert.EndsWith(".matxml", erFlver.Materials[0].MTD);
        Assert.Contains(erFlver.Materials[0].Textures, t => t.Path.EndsWith("m30_stone_a.tif"));
        Assert.Equal(new Vector3(-2, 0, -2), erFlver.Header.BoundingBoxMin);
        Assert.Equal(new Vector3(2, 0, 2), erFlver.Header.BoundingBoxMax);

        // Round-trip FLVER2 write/read + Havok 2018 collision bake
        var reloaded = FLVER2.Read(erFlver.Write(DCX.Type.None));
        Assert.Equal(ERWorldCreatorConstants.ErFlverVersion, reloaded.Header.Version);

        var extracted = ERHavokCollisionBuilder.ExtractFromFlver2(reloaded, Matrix4x4.Identity, 2, flipWinding: true);
        Assert.Equal(1, extracted.TriangleCount);
        var doc = ERHavokCollisionBuilder.BuildStandaloneErDocument(extracted.Vertices, extracted.Indices, extracted.TriangleMaterials, "aeg950_001_h", 2);
        var hkxBndBytes = ERHavokCollisionBuilder.PackAssetGeomHkxBnd("aeg950_001", doc, "h");
        using var hkxBnd = BND4.Read(hkxBndBytes);
        Assert.Single(hkxBnd.Files);
    }

    [Fact]
    public void CharacterPortService_UpgradesDs3Hk2014AndNightreignHk2018SkeletonAndAnimToErHk2018()
    {
        // 1. Construct a DS3 Havok 2014 packfile with hkaSkeleton + hkaSplineCompressedAnimation + hkaAnimationBinding + root motion
        var hk14Root = new Havok.hk2014.hkRootLevelContainer();
        var animContainer = new Havok.hk2014.hkaAnimationContainer();

        var skel = new Havok.hk2014.hkaSkeleton
        {
            m_name = "c3010",
            m_parentIndices = [-1, 0],
            m_bones =
            [
                new Havok.hk2014.hkaBone { m_name = "Master", m_lockTranslation = false },
                new Havok.hk2014.hkaBone { m_name = "Pelvis", m_lockTranslation = true }
            ],
            m_referencePose =
            [
                new Havok.hk2014.hkQsTransform { m_translation = Vector4.Zero, m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new Havok.hk2014.hkQsTransform { m_translation = new(0, 1, 0, 0), m_rotation = Quaternion.Identity, m_scale = Vector4.One }
            ]
        };
        animContainer.m_skeletons.Add(skel);

        var spline = new Havok.hk2014.hkaSplineCompressedAnimation
        {
            m_type = Havok.hk2014.hkaAnimation.AnimationType.HK_SPLINE_COMPRESSED_ANIMATION,
            m_duration = 1.0f,
            m_numberOfTransformTracks = 2,
            m_numFrames = 30,
            m_numBlocks = 1,
            m_maxFramesPerBlock = 256,
            m_frameDuration = 1.0f / 30.0f,
            m_extractedMotion = new Havok.hk2014.hkaDefaultAnimatedReferenceFrame
            {
                m_up = Vector4.UnitY,
                m_forward = Vector4.UnitZ,
                m_duration = 1.0f,
                m_referenceFrameSamples = [Vector4.Zero, new(0, 0, 2, 0)]
            },
            m_blockOffsets = [0],
            m_maskAndQuantizationSize = 8,
            m_data = new byte[16].ToList()
        };
        animContainer.m_animations.Add(spline);
        animContainer.m_bindings.Add(new Havok.hk2014.hkaAnimationBinding
        {
            m_originalSkeletonName = "c3010",
            m_animation = spline,
            m_transformTrackToBoneIndices = [0, 1]
        });

        hk14Root.m_namedVariants.Add(new Havok.hk2014.hkRootLevelContainer.NamedVariant
        {
            m_name = "Merged Animation Container",
            m_className = "hkaAnimationContainer",
            m_variant = animContainer
        });

        var ds3PackfileBytes = new HavokPackfileSerializer(HavokFile.ClassSetFor(HavokProfile.DS3)).Write(hk14Root);

        // Upgrade DS3 hk2014 -> ER hk2018 TAG0
        var erHkxBytes = ERCrossGameCharacterPortService.UpgradeHavokToEr2018(ds3PackfileBytes, ERPortSourceGame.DS3);
        var erDoc = HavokFile.Read(erHkxBytes, HavokProfile.ER);
        Assert.Equal(HavokContainer.Tagfile, erDoc.Source.Container);
        Assert.Equal(HavokSdk.Hk2018, erDoc.Source.Sdk);

        var erSkel = erDoc.ObjectsOf<Havok.hk2018.hkaSkeleton>().Single();
        Assert.Equal("c3010", erSkel.m_name);
        Assert.Equal(2, erSkel.m_bones.Count);
        Assert.Equal("Pelvis", erSkel.m_bones[1].m_name);

        var erSpline = erDoc.ObjectsOf<Havok.hk2018.hkaSplineCompressedAnimation>().Single();
        Assert.Equal(30, erSpline.m_numFrames);
        Assert.NotNull(erSpline.m_extractedMotion);

        // 2. Also verify Nightreign (HavokProfile.NR) -> ER (HavokProfile.ER) clean re-serialization
        var nrBytes = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.NR), TagfileDialect.Hk2018).Write(erDoc.Root);
        var erFromNrBytes = ERCrossGameCharacterPortService.UpgradeHavokToEr2018(nrBytes, ERPortSourceGame.Nightreign);
        var erFromNrDoc = HavokFile.Read(erFromNrBytes, HavokProfile.ER);
        Assert.Equal("c3010", erFromNrDoc.ObjectsOf<Havok.hk2018.hkaSkeleton>().Single().m_name);
    }

    [Fact]
    public void CharacterPortService_RemapsDs3TaeToErSdtAndScaffoldsParams()
    {
        // 1. TAE remap test
        var ds3Tae = new TAE
        {
            Format = TAE.TAEFormat.DS3,
            BigEndian = false,
            ID = 3010,
            EventBank = 1,
            Animations = new List<TAE.Animation>()
        };

        var anim = new TAE.Animation(3000, new TAE.Animation.AnimMiniHeader.Standard(), "a000_003000.hkx")
        {
            Events = new List<TAE.Event>(),
            EventGroups = new List<TAE.EventGroup>()
        };
        var grp = new TAE.EventGroup(1);
        anim.EventGroups.Add(grp);

        // Safe attack event (Type 1)
        anim.Events.Add(new TAE.Event(0.2f, 0.6f, 1, 0, new byte[16], false) { Group = grp });
        // Sound event (Type 128) with DS3 SoundID = 12345 at offset 4
        var sndBytes = new byte[16];
        BitConverter.TryWriteBytes(sndBytes.AsSpan(4, 4), 12345);
        anim.Events.Add(new TAE.Event(0.1f, 0.2f, 128, 0, sndBytes, false) { Group = grp });
        // Incompatible DS3-only event (Type 999)
        anim.Events.Add(new TAE.Event(0.0f, 1.0f, 999, 0, new byte[8], false) { Group = grp });
        ds3Tae.Animations.Add(anim);

        var erTae = ERCrossGameCharacterPortService.RemapTaeToEldenRing(
            ds3Tae,
            "c8500",
            new ERTaeRemapOptions { StripIncompatibleEvents = true, RemapSoundsToFallback = true, FallbackSoundId = 1000000 },
            out var stats);

        Assert.Equal(TAE.TAEFormat.SDT, erTae.Format);
        Assert.Equal(2, stats.KeptEventCount);
        Assert.Equal(1, stats.StrippedEventCount);
        Assert.Equal(1, stats.RemappedSoundCount);
        Assert.Contains(999, stats.StrippedEventTypes);

        var roundTripped = TAE.Read(erTae.Write(ERWorldCreatorConstants.ErDcxType));
        Assert.Equal(TAE.TAEFormat.SDT, roundTripped.Format);
        Assert.Equal(2, roundTripped.Animations.Count);
        var roundTripped3000 = roundTripped.Animations.Single(a => a.ID == 3000);
        Assert.Equal(2, roundTripped3000.Events.Count);
        var remappedSnd = roundTripped3000.Events.Single(e => e.Type == 128);
        Assert.Equal(1000000, BitConverter.ToInt32(remappedSnd.GetParameterBytes(false), 4));

        // Verify ER default idle anim ID 0 (a000_000000.hkt) was synthesized when source omitted it
        Assert.Contains(roundTripped.Animations, a => a.ID == 0 && a.AnimFileName.Equals("a000_000000.hkt", StringComparison.OrdinalIgnoreCase));

        // 2. Param row scaffolding test using real ER ParamDefs (including ChrModelParam)
        var npcDef = RequiredDef("NpcParam.xml");
        var thinkDef = RequiredDef("NpcThinkParam.xml");
        var atkDef = RequiredDef("AtkParam.xml");
        var chrModelDef = RequiredDef("ChrModelParam.xml");

        var npcParam = new Param(npcDef);
        var templateNpc = new Param.Row(30100000, "Banished Knight", npcParam);
        templateNpc["behaviorVariationId"].Value.SetValue(301000);
        npcParam.AddRow(templateNpc);

        var chrModelParam = new Param(chrModelDef);
        var templateCmp = new Param.Row(3010, "Banished Knight", chrModelParam);
        templateCmp["modelMemoryType"].Value.SetValue((byte)3);
        templateCmp["texMemoryType"].Value.SetValue((byte)3);
        templateCmp["cameraDitherFadeId"].Value.SetValue((short)101);
        templateCmp["reportAnimMemSizeMb"].Value.SetValue(12.0f);
        chrModelParam.AddRow(templateCmp);

        var thinkParam = new Param(thinkDef);
        thinkParam.AddRow(new Param.Row(30100000, "Banished Knight", thinkParam));
        var atkParam = new Param(atkDef);
        atkParam.AddRow(new Param.Row(301000000, "Atk 0", atkParam));

        var dict = new Dictionary<string, Param>
        {
            ["NpcParam"] = npcParam,
            ["ChrModelParam"] = chrModelParam,
            ["NpcThinkParam"] = thinkParam,
            ["AtkParam_Npc"] = atkParam
        };

        // Without BehaviorParam_NPC rows for 850000, keep template's valid behaviorVariationId
        var updated = ERCrossGameCharacterPortService.ScaffoldEnemyParams(
            dict, "c8500", 85000000, 85000000, ERCrossGameCharacterPortService.DefaultParamTemplates[1]);

        Assert.Contains("NpcParam[85000000]", updated);
        Assert.Contains("ChrModelParam[8500]", updated);
        Assert.Contains("NpcThinkParam[85000000]", updated);
        var spawnedNpc = Assert.Single(npcParam.Rows, r => r.ID == 85000000);
        Assert.Equal(301000, Convert.ToInt32(spawnedNpc["behaviorVariationId"].Value.Value));

        var spawnedCmp = Assert.Single(chrModelParam.Rows, r => r.ID == 8500);
        Assert.Equal((byte)3, Convert.ToByte(spawnedCmp["modelMemoryType"].Value.Value));
        Assert.Equal((byte)3, Convert.ToByte(spawnedCmp["texMemoryType"].Value.Value));
        Assert.Equal((short)101, Convert.ToInt16(spawnedCmp["cameraDitherFadeId"].Value.Value));
        Assert.Equal(12.0f, Convert.ToSingle(spawnedCmp["reportAnimMemSizeMb"].Value.Value));

        // With matching BehaviorParam_NPC row for 850100, update behaviorVariationId & scaffold AtkParam_Npc
        var behaviorDef = RequiredDef("BehaviorParam.xml");
        var behaviorParam = new Param(behaviorDef);
        behaviorParam.AddRow(new Param.Row(850100000, "Custom Behavior", behaviorParam));
        dict["BehaviorParam_NPC"] = behaviorParam;

        var updatedMatched = ERCrossGameCharacterPortService.ScaffoldEnemyParams(
            dict, "c8501", 85010000, 85010000, ERCrossGameCharacterPortService.DefaultParamTemplates[1]);

        Assert.Contains("AtkParam_Npc[850100000]", updatedMatched);
        var matchedNpc = Assert.Single(npcParam.Rows, r => r.ID == 85010000);
        Assert.Equal(850100, Convert.ToInt32(matchedNpc["behaviorVariationId"].Value.Value));
    }

    [Fact]
    public void FlverConverter_RemapsSkinnedMeshLocalBoneIndicesAndPreservesNightreignMatxml()
    {
        // 1. DS3 skinned mesh: vertex BoneIndices[0] = 0 -> mesh.BoneIndices[0] = 2 => global node 2
        var ds3Chr = new FLVER2();
        ds3Chr.Header.Version = 0x20014;
        ds3Chr.Header.Unicode = true;
        ds3Chr.Nodes.Add(new FLVER.Node { Name = "Master", Flags = FLVER.Node.NodeFlags.Bone });
        ds3Chr.Nodes.Add(new FLVER.Node { Name = "Pelvis", Flags = FLVER.Node.NodeFlags.Bone });
        ds3Chr.Nodes.Add(new FLVER.Node { Name = "Spine", Flags = FLVER.Node.NodeFlags.Bone });

        var layout = new FLVER2.BufferLayout
        {
            new(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices, 0),
            new(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights, 0),
            new(FLVER.LayoutType.Short2, FLVER.LayoutSemantic.UV, 0)
        };
        ds3Chr.BufferLayouts.Add(layout);

        var mat = new FLVER2.Material("Body", @"N:\FDP\data\Model\chr\c3010\mtd\C[AMSN].mtd", 0);
        ds3Chr.Materials.Add(mat);

        var mesh = new FLVER2.Mesh
        {
            MaterialIndex = 0,
            UseBoneWeights = true,
            BoneIndices = [2]
        };
        mesh.VertexBuffers.Add(new FLVER2.VertexBuffer(0));
        var v = new FLVER.Vertex(1, 0, 0)
        {
            Position = new(0, 1, 0),
            Normal = Vector3.UnitY
        };
        var bi = v.BoneIndices;
        bi[0] = 0;
        v.BoneIndices = bi;
        var bw = v.BoneWeights;
        bw[0] = 1f;
        v.BoneWeights = bw;
        v.UVs.Add(new(0, 0, 0));
        mesh.Vertices.Add(v);
        ds3Chr.Meshes.Add(mesh);

        ERCrossGameFlverMaterialConverter.ConvertFlverToEldenRing(
            ds3Chr, ERPortSourceGame.DS3, isSkinnedCharacter: true, out _);

        Assert.Empty(ds3Chr.Meshes[0].BoneIndices);
        Assert.Equal(2, ds3Chr.Meshes[0].Vertices[0].BoneIndices[0]);

        // 2. Nightreign FLVER material & sampler ParamName preservation when MaterialBank is null
        var nrChr = new FLVER2();
        var nrMat = new FLVER2.Material("KnightArmor", @"N:\CL\data\Material\mtd\chr\matxml\c4354_armor.matxml", 0);
        nrMat.Textures.Add(new FLVER2.Texture("C[AMSN]_Custom_AlbedoMap", @"N:\CL\data\INTERROOT_win64\chr\tex\c4354_a.tif", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        nrChr.Materials.Add(nrMat);

        int remapped = ERCrossGameFlverMaterialConverter.RemapMaterialsToEldenRing(
            nrChr, ERPortSourceGame.Nightreign, isCharacter: true, erMaterialBank: null);

        Assert.Equal(0, remapped);
        Assert.Equal(@"N:\CL\data\Material\mtd\chr\matxml\c4354_armor.matxml", nrChr.Materials[0].MTD);
        Assert.Equal("C[AMSN]_Custom_AlbedoMap", nrChr.Materials[0].Textures[0].ParamName);
    }

    [Fact]
    public void PortEnemyToEldenRing_WritesErHighLowTexBndSkipsNonAnimHkxPreservesMultiTaeAndSafeLua()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "SmithboxM5PortTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var srcDir = Path.Combine(tempRoot, "DS3Source");
            var erProjDir = Path.Combine(tempRoot, "ERProject");
            Directory.CreateDirectory(Path.Combine(srcDir, "chr"));
            Directory.CreateDirectory(Path.Combine(srcDir, "script"));
            Directory.CreateDirectory(erProjDir);

            // Build DS3 c4354.chrbnd.dcx (FLVER + valid hkaSkeleton HKX + non-anim cloth/physics HKX + TPF)
            var flver = new FLVER2();
            flver.Header.Version = 0x20014;
            flver.Header.Unicode = true;
            flver.Nodes.Add(new FLVER.Node { Name = "Master", Flags = FLVER.Node.NodeFlags.Bone });
            var layout = new FLVER2.BufferLayout
            {
                new(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position, 0),
                new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal, 0),
                new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Tangent, 0),
                new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices, 0),
                new(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights, 0),
                new(FLVER.LayoutType.Short2, FLVER.LayoutSemantic.UV, 0)
            };
            flver.BufferLayouts.Add(layout);
            var body = new FLVER2.Material("#05#Body", @"N:\FDP\data\Model\chr\c4354\mtd\C[AMSN].mtd", 0);
            body.Textures.Add(new FLVER2.Texture("g_DiffuseTexture", @"N:\FDP\c4354_a.tga", Vector2.One,
                FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
            flver.Materials.Add(body);
            flver.Dummies.Add(new FLVER.Dummy { ReferenceID = 10, AttachBoneIndex = 0 });
            flver.Dummies.Add(new FLVER.Dummy { ReferenceID = 11, AttachBoneIndex = 0, Position = Vector3.UnitX });
            var mesh = new FLVER2.Mesh { NodeIndex = 0, UseBoneWeights = true, VertexBuffers = [new(0)] };
            foreach (var p in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
            {
                var vertex = new FLVER.Vertex(1, 1, 0) { Position = p, Normal = Vector3.UnitZ };
                vertex.UVs.Add(p);
                vertex.Tangents.Add(Vector4.UnitX);
                vertex.BoneWeights[0] = 1;
                mesh.Vertices.Add(vertex);
            }
            mesh.FaceSets.Add(new FLVER2.FaceSet { Indices = [0, 1, 2] });
            flver.Meshes.Add(mesh);

            var hkSkelRoot = new Havok.hk2014.hkRootLevelContainer();
            var hkSkelAnim = new Havok.hk2014.hkaAnimationContainer();
            hkSkelAnim.m_skeletons.Add(new Havok.hk2014.hkaSkeleton
            {
                m_name = "c4354",
                m_parentIndices = [-1],
                m_bones = [new Havok.hk2014.hkaBone { m_name = "Master" }],
                m_referencePose = [new Havok.hk2014.hkQsTransform { m_scale = Vector4.One, m_rotation = Quaternion.Identity }]
            });
            hkSkelRoot.m_namedVariants.Add(new Havok.hk2014.hkRootLevelContainer.NamedVariant
            {
                m_name = "Merged Animation Container",
                m_className = "hkaAnimationContainer",
                m_variant = hkSkelAnim
            });
            var ds3Serializer = new HavokPackfileSerializer(HavokFile.ClassSetFor(HavokProfile.DS3));
            var skelBytes = ds3Serializer.Write(hkSkelRoot);
            var physicsEmptyRoot = ds3Serializer.Write(new Havok.hk2014.hkRootLevelContainer());

            var dds = new DDS
            {
                dwFlags = DDS.DDSD.CAPS | DDS.DDSD.HEIGHT | DDS.DDSD.WIDTH | DDS.DDSD.PIXELFORMAT,
                dwHeight = 4,
                dwWidth = 4,
                dwPitchOrLinearSize = 8,
                dwMipMapCount = 1,
                ddspf = new DDS.PIXELFORMAT { dwFlags = DDS.DDPF.FOURCC, dwFourCC = "DXT1" },
                dwCaps = DDS.DDSCAPS.TEXTURE
            };
            var ddsBytes = dds.Write(new byte[8]);

            var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Compression = DCX.Type.None };
            tpf.Textures.Add(new TPF.Texture(TPF.TPFPlatform.PC)
            {
                Name = "c4354_a",
                Format = 0,
                Bytes = ddsBytes
            });

            var chrBnd = new BND4
            {
                Version = "07D7R6",
                Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                Unicode = true,
                Extended = 4,
                Compression = DCX.Type.DCX_DFLT_10000_44_9
            };
            chrBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, @"N:\FDP\data\INTERROOT_win64\chr\c4354\sib\c4354.flver", flver.Write(DCX.Type.None)));
            chrBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 300, @"N:\FDP\data\INTERROOT_win64\chr\c4354\hkx\c4354.hkx", skelBytes));
            chrBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 301, @"N:\FDP\data\INTERROOT_win64\chr\c4354\hkx\c4354_c.hkx", physicsEmptyRoot));
            chrBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 400, @"N:\FDP\data\INTERROOT_win64\chr\c4354\tex\c4354.tpf", tpf.Write()));
            File.WriteAllBytes(Path.Combine(srcDir, "chr", "c4354.chrbnd.dcx"), chrBnd.Write());

            // Build DS3 c4354.anibnd.dcx with 2 distinct TAE files
            var tae0 = new TAE { Format = TAE.TAEFormat.DS3, ID = 4354, EventBank = 1, Flags = [0, 0, 1, 0, 0, 0, 0, 0], Animations = [] };
            var tae1 = new TAE { Format = TAE.TAEFormat.DS3, ID = 4355, EventBank = 1, Flags = [0, 0, 1, 0, 0, 0, 0, 0], Animations = [] };
            var judge = new byte[16];
            BitConverter.TryWriteBytes(judge.AsSpan(8), 10);
            var melee = new TAE.EventGroup(1);
            var sound = new TAE.EventGroup(128);
            var effect = new TAE.EventGroup(96);
            tae0.Animations.Add(new TAE.Animation(3000, new TAE.Animation.AnimMiniHeader.Standard(), "a000_003000.hkx")
            {
                EventGroups = [melee, sound, effect],
                Events = [
                    new TAE.Event(0.2f, 0.5f, 1, 0, judge, false) { Group = melee },
                    new TAE.Event(0.1f, 0.2f, 128, 0, new byte[16], false) { Group = sound },
                    new TAE.Event(0.3f, 0.5f, 96, 0, new byte[16], false) { Group = effect }
                ]
            });
            var aniBnd = new BND4
            {
                Version = "07D7R6",
                Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                Unicode = true,
                Extended = 4,
                Compression = DCX.Type.DCX_DFLT_10000_44_9
            };
            aniBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000000, @"N:\FDP\data\INTERROOT_win64\chr\c4354\hkx\skeleton.hkx", skelBytes));
            aniBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000000020, @"N:\FDP\data\INTERROOT_win64\chr\c4354\hkx\a000_000020.hkx", ERMilestone5HavokTests.Ds3Clip()));
            aniBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000003000, @"N:\FDP\data\INTERROOT_win64\chr\c4354\hkx\a000_003000.hkx", ERMilestone5HavokTests.Ds3Clip()));
            aniBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 5000001, @"N:\FDP\data\INTERROOT_win64\chr\c4354\tae\a01.tae", tae1.Write(DCX.Type.None)));
            aniBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 5000000, @"N:\FDP\data\INTERROOT_win64\chr\c4354\tae\a00.tae", tae0.Write(DCX.Type.None)));
            File.WriteAllBytes(Path.Combine(srcDir, "chr", "c4354.anibnd.dcx"), aniBnd.Write());

            // Build DS3 c4354.luabnd.dcx containing Lua 5.0 bytecode signature (\x1BLua)
            var luaBnd = new BND4
            {
                Version = "07D7R6",
                Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                Unicode = true,
                Extended = 4,
                Compression = DCX.Type.DCX_DFLT_10000_44_9
            };
            luaBnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000, @"N:\FDP\data\INTERROOT_win64\script\ai\out\bin\435400_battle.lua", new byte[] { 0x1B, (byte)'L', (byte)'u', (byte)'a', 0x50, 0x00 }));
            File.WriteAllBytes(Path.Combine(srcDir, "script", "c4354.luabnd.dcx"), luaBnd.Write());

            var erProject = new ProjectEntry();
            erProject.Locator = new ProjectFileLocator(erProject);
            erProject.VFS = new ProjectVFS(erProject)
            {
                ProjectFS = new RealVirtualFileSystem(erProjDir, false)
            };

            var request = new ERCharacterPortRequest
            {
                SourceGame = ERPortSourceGame.DS3,
                SourceDirectory = srcDir,
                SourceChrId = "c4354",
                TargetChrId = "c8500",
                ScaffoldParams = false,
                AttachAiScript = true,
                PortSourceLuaIfPresent = true
            };
            var aniPath = Path.Combine(srcDir, "chr", "c4354.anibnd.dcx");
            var good = File.ReadAllBytes(aniPath);
            File.WriteAllBytes(aniPath, [1, 2, 3]);
            var failed = ERCrossGameCharacterPortService.PortEnemyToEldenRing(erProject, request);
            Assert.False(failed.Success);
            Assert.Empty(Directory.GetFiles(erProjDir, "*", SearchOption.AllDirectories));
            File.WriteAllBytes(aniPath, good);
            var res = ERCrossGameCharacterPortService.PortEnemyToEldenRing(erProject, request);

            Assert.True(res.Success, res.Error);
            Assert.Equal("/chr/c8500_h.texbnd.dcx", res.TexBndVfsPath);
            Assert.Equal(1, res.UpgradedSkeletonFiles);
            Assert.True(File.Exists(Path.Combine(erProjDir, "chr", "c8500_h.texbnd.dcx")));
            Assert.True(File.Exists(Path.Combine(erProjDir, "chr", "c8500_l.texbnd.dcx")));
            Assert.False(File.Exists(Path.Combine(erProjDir, "chr", "c8500.texbnd.dcx")));

            // Verify ER _h and _l texbnds follow id=100 c8500_h.tpf / c8500_l.tpf convention with ER PC Encoding=1 and _l texture suffix
            using (var hiBnd = BND4.Read(File.ReadAllBytes(Path.Combine(erProjDir, "chr", "c8500_h.texbnd.dcx"))))
            {
                var entry = Assert.Single(hiBnd.Files);
                Assert.Equal(100, entry.ID);
                Assert.EndsWith("c8500_h.tpf", entry.Name, StringComparison.OrdinalIgnoreCase);
                var hiTpf = TPF.Read(entry.Bytes.ToArray());
                Assert.Equal((byte)1, hiTpf.Encoding);
                Assert.Equal("c4354_a", hiTpf.Textures[0].Name);
            }
            using (var loBnd = BND4.Read(File.ReadAllBytes(Path.Combine(erProjDir, "chr", "c8500_l.texbnd.dcx"))))
            {
                var entry = Assert.Single(loBnd.Files);
                Assert.Equal(100, entry.ID);
                Assert.EndsWith("c8500_l.tpf", entry.Name, StringComparison.OrdinalIgnoreCase);
                var loTpf = TPF.Read(entry.Bytes.ToArray());
                Assert.Equal((byte)1, loTpf.Encoding);
                Assert.Equal("c4354_a_l", loTpf.Textures[0].Name);
            }

            // Verify chrbnd kept converted FLVER (id=200), omitted incompatible DS3 c4354_c.hkx, and synthesized ER physics/ragdoll id=300 c8500.hkx
            using var outChrBnd = BND4.Read(File.ReadAllBytes(Path.Combine(erProjDir, "chr", "c8500.chrbnd.dcx")));
            Assert.Single(outChrBnd.Files, f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
            var outPhysicsHkx = Assert.Single(outChrBnd.Files, f => f.ID == 300 && f.Name.EndsWith("c8500.hkx", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(outChrBnd.Files, f => f.ID == 301 || f.Name.Contains("_c.hkx", StringComparison.OrdinalIgnoreCase));
            var outPhysDoc = HavokFile.Read(outPhysicsHkx.Bytes.ToArray(), HavokProfile.ER);
            Assert.Equal(5, ((Havok.hk2018.hkRootLevelContainer)outPhysDoc.Root).m_namedVariants.Count);

            // Verify anibnd IDs are strictly sorted ascending, skeleton.hkx is lowercase with m_name=c8500, and idle a000_000000.hkx is synthesized
            using var outAniBnd = BND4.Read(File.ReadAllBytes(Path.Combine(erProjDir, "chr", "c8500.anibnd.dcx")));
            var aniIds = outAniBnd.Files.Select(f => f.ID).ToList();
            Assert.Equal(aniIds.OrderBy(id => id).ToList(), aniIds);
            var outSkelEntry = Assert.Single(outAniBnd.Files, f => f.ID == 1000000);
            Assert.EndsWith(@"\skeleton.hkx", outSkelEntry.Name, StringComparison.Ordinal);
            var outSkelDoc = HavokFile.Read(outSkelEntry.Bytes.ToArray(), HavokProfile.ER);
            Assert.Equal("c8500", outSkelDoc.ObjectsOf<Havok.hk2018.hkaSkeleton>().Single().m_name);
            Assert.Contains(outAniBnd.Files, f => f.ID == 1000000000 && f.Name.EndsWith("a000_000000.hkx", StringComparison.OrdinalIgnoreCase));
            var outTaes = outAniBnd.Files.Where(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Equal(2, outTaes.Count);
            Assert.Equal([5000000, 5000001], outTaes.Select(t => t.ID).ToArray());
            Assert.Equal(1, res.TaeStats.RemappedSoundCount);
            Assert.Equal(1, res.TaeStats.RemappedVfxCount);
            Assert.Contains(res.Warnings, w => w.Contains("a00.tae"));
            Assert.Contains(outTaes, f => f.Name.EndsWith("a00.tae", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(outTaes, f => f.Name.EndsWith("a01.tae", StringComparison.OrdinalIgnoreCase));
            var parsedTae0 = TAE.Read(outTaes[0].Bytes.ToArray());
            Assert.Equal(36, parsedTae0.EventBank);
            Assert.Equal(new byte[] { 1, 0, 1, 2, 2, 1, 1, 1 }, parsedTae0.Flags);

            // Verify luabnd uses ER's {battleGoalId}_battle.luabnd.dcx path with .lua + .luagnl and numeric RegisterTableGoal(850000, ...)
            using var outLuaBnd = BND4.Read(File.ReadAllBytes(Path.Combine(erProjDir, "script", "850000_battle.luabnd.dcx")));
            Assert.Equal(2, outLuaBnd.Files.Count);
            var luaEntry = Assert.Single(outLuaBnd.Files, f => f.ID == 1000 && f.Name.EndsWith("850000_battle.lua", StringComparison.OrdinalIgnoreCase));
            Assert.Single(outLuaBnd.Files, f => f.ID == 1000000 && f.Name.EndsWith("850000_battle.luagnl", StringComparison.OrdinalIgnoreCase));
            var luaText = System.Text.Encoding.UTF8.GetString(luaEntry.Bytes.ToArray());
            Assert.Contains("RegisterTableGoal(850000, \"c8500_Battle\")", luaText, StringComparison.Ordinal);
            Assert.Empty(ERLuaScriptService.ValidateLuaSyntax(luaText).Where(d => d.Severity == "Error"));
            Assert.Contains("local atkId = 3000", luaText);
            Assert.DoesNotContain("3001", luaText);
            Assert.False(ERCrossGameCharacterPortService.PortEnemyToEldenRing(erProject, request).Success);
            VerifyGameplayPort(tempRoot, srcDir, good);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void FlverConverter_MapsDs3CharacterToRealErCArsnDeduplicatesDummyNormalsAndPreservesRigidMeshes()
    {
        var flver = new FLVER2();
        flver.Header.Version = 0x20014;
        flver.Header.Unicode = true;
        flver.Nodes.Add(new FLVER.Node { Name = "Master", Flags = FLVER.Node.NodeFlags.Bone });
        flver.Nodes.Add(new FLVER.Node { Name = "WeaponBone", Flags = FLVER.Node.NodeFlags.Bone });

        // Layout 0: Skinned; Layout 1: Rigid (no BoneIndices/BoneWeights)
        flver.BufferLayouts.Add(new FLVER2.BufferLayout
        {
            new(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices, 0),
            new(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights, 0),
            new(FLVER.LayoutType.Short2, FLVER.LayoutSemantic.UV, 0)
        });
        flver.BufferLayouts.Add(new FLVER2.BufferLayout
        {
            new(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position, 0),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal, 0),
            new(FLVER.LayoutType.Short2, FLVER.LayoutSemantic.UV, 0)
        });

        var bodyMat = new FLVER2.Material("#00#Body", @"N:\FDP\data\Model\chr\c3060\mtd\C[AMSN]_e.mtd", 0);
        bodyMat.Textures.Add(new FLVER2.Texture("g_DiffuseTexture", @"N:\FDP\data\tex\c3060_a.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        bodyMat.Textures.Add(new FLVER2.Texture("g_BumpmapTexture", @"N:\FDP\data\tex\c3060_n.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        bodyMat.Textures.Add(new FLVER2.Texture("g_BumpmapTexture2", @"N:\FDP\data\tex\SYSTEX_DummyNormal.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        bodyMat.Textures.Add(new FLVER2.Texture("g_SpecularTexture", @"N:\FDP\data\tex\c3060_r.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        bodyMat.Textures.Add(new FLVER2.Texture("g_DisplacementTexture", @"N:\FDP\data\tex\dummy128.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        flver.Materials.Add(bodyMat);

        var wepMat = new FLVER2.Material("#05#Weapon", @"N:\FDP\data\Model\chr\c3060\mtd\C[AMSN]_e.mtd", 0);
        wepMat.Textures.Add(new FLVER2.Texture("g_DiffuseTexture", @"N:\FDP\data\tex\c3060_weapon_a.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        wepMat.Textures.Add(new FLVER2.Texture("g_EmissiveTexture", @"N:\FDP\data\tex\c3060_weapon_e.tga", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        flver.Materials.Add(wepMat);

        var skinnedMesh = new FLVER2.Mesh { MaterialIndex = 0, UseBoneWeights = true };
        skinnedMesh.VertexBuffers.Add(new FLVER2.VertexBuffer(0));
        var sv0 = new FLVER.Vertex(1, 0, 0) { Position = new(-1f, 0f, -1f), Normal = Vector3.UnitY };
        sv0.UVs.Add(Vector3.Zero);
        var sv1 = new FLVER.Vertex(1, 0, 0) { Position = new(1f, 4f, 3f), Normal = Vector3.UnitY };
        sv1.UVs.Add(Vector3.Zero);
        skinnedMesh.Vertices.AddRange([sv0, sv1]);

        var rigidMesh = new FLVER2.Mesh { MaterialIndex = 1, NodeIndex = 1, UseBoneWeights = false };
        rigidMesh.VertexBuffers.Add(new FLVER2.VertexBuffer(1));
        var rv = new FLVER.Vertex(1, 0, 0) { Position = Vector3.UnitX, Normal = Vector3.UnitY };
        rv.UVs.Add(Vector3.Zero);
        rigidMesh.Vertices.Add(rv);

        flver.Meshes.AddRange([skinnedMesh, rigidMesh]);

        ERCrossGameFlverMaterialConverter.ConvertFlverToEldenRing(flver, ERPortSourceGame.DS3, isSkinnedCharacter: true, out var notes);
        ERCrossGameFlverMaterialConverter.RemapMaterialsToEldenRing(flver, ERPortSourceGame.DS3, isCharacter: true, null, notes);

        Assert.True(flver.Meshes[0].UseBoneWeights);
        Assert.False(flver.Meshes[1].UseBoneWeights);
        Assert.Equal(2, flver.Header.Unk5D);
        Assert.True(flver.Nodes[0].Flags.HasFlag(FLVER.Node.NodeFlags.Bone));
        Assert.True(flver.Nodes[1].Flags.HasFlag(FLVER.Node.NodeFlags.Mesh));
        Assert.All(flver.BufferLayouts, layout =>
            Assert.Contains(layout, m => m.Semantic == FLVER.LayoutSemantic.VertexColor && m.Type == FLVER.LayoutType.UByte4Norm && m.Index == 1));
        Assert.Single(flver.GXLists);
        Assert.Equal("GX00", flver.GXLists[0][0].ID);
        Assert.Equal(102, flver.GXLists[0][0].Unk04);
        Assert.Equal(40, flver.GXLists[0][0].Data.Length);
        Assert.Equal(0, flver.Materials[0].GXIndex);
        Assert.Equal(0, flver.Materials[1].GXIndex);

        // Character Mesh.BoundingBox uses positive HalfExtents (Min), Zero rotation (Max), and Center (Unk)
        Assert.Equal(new Vector3(1f, 2f, 2f), flver.Meshes[0].BoundingBox.Min);
        Assert.Equal(Vector3.Zero, flver.Meshes[0].BoundingBox.Max);
        Assert.Equal(new Vector3(0f, 2f, 1f), flver.Meshes[0].BoundingBox.Unk);

        Assert.Equal(ERCrossGameFlverMaterialConverter.ErChrMatbinAmsnStandard, flver.Materials[0].MTD);
        var normalTex = Assert.Single(flver.Materials[0].Textures, t => t.ParamName == "C_AMSN__snp_Texture2D_7_NormalMap_4");
        Assert.EndsWith("c3060_n.tif", normalTex.Path);
        Assert.DoesNotContain(flver.Materials[0].Textures, t => t.ParamName == "g_DisplacementTexture");
        Assert.DoesNotContain(flver.Materials[0].Textures, t => t.ParamName == "g_BloodMaskTexture");

        Assert.Equal(ERCrossGameFlverMaterialConverter.ErChrMatbinAmsnGlow, flver.Materials[1].MTD);
        var emissiveTex = Assert.Single(flver.Materials[1].Textures, t => t.ParamName == "C_AMSN__Glow_Int__snp_Texture2D_1_EmissiveMap");
        Assert.EndsWith("c3060_weapon_e.tif", emissiveTex.Path);

        var reloadedChr = FLVER2.Read(flver.Write(DCX.Type.None));
        Assert.Equal(2, reloadedChr.Meshes.Count);

        var masks = ERCrossGameFlverMaterialConverter.ExtractMaterialModelMasks(flver);
        Assert.Equal([0, 5], masks.OrderBy(x => x).ToArray());
    }

    [Fact]
    public void FlverConverter_InlinesNightreignMatbinTexturePathsWhenEmptyInFlver()
    {
        var flver = new FLVER2();
        var nrMat = new FLVER2.Material("Body", @"N:\CL\data\Material\mtd\chr\matxml\c2120_body.matxml", 0);
        nrMat.Textures.Add(new FLVER2.Texture("C[AMSN]_snp_Texture2D_0_AlbedoMap", "", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        nrMat.Textures.Add(new FLVER2.Texture("C[AMSN]_snp_Texture2D_2_NormalMap", "", Vector2.One, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0, 0, 0));
        flver.Materials.Add(nrMat);

        var nrMatbin = new MATBIN
        {
            ShaderPath = @"N:\CL\data\Material\spx\C[AMSN].spx",
            Samplers =
            [
                new MATBIN.Sampler { Type = "C[AMSN]_snp_Texture2D_0_AlbedoMap", Path = @"N:\CL\data\INTERROOT_win64\chr\tex\c2120_a.tif", Unk14 = Vector2.One },
                new MATBIN.Sampler { Type = "C[AMSN]_snp_Texture2D_2_NormalMap", Path = @"N:\CL\data\INTERROOT_win64\chr\tex\c2120_n.tif", Unk14 = Vector2.One }
            ]
        };

        ERCrossGameFlverMaterialConverter.RemapMaterialsToEldenRing(
            flver,
            ERPortSourceGame.Nightreign,
            isCharacter: true,
            erMaterialBank: null,
            notes: null,
            sourceMatbinLookup: stem => stem == "c2120_body" ? nrMatbin : null);

        Assert.EndsWith("c2120_a.tif", flver.Materials[0].Textures[0].Path);
        Assert.EndsWith("c2120_n.tif", flver.Materials[0].Textures[1].Path);
    }

    [Fact]
    public void CharacterPortService_SanitizesExistingNpcParamRetargetAndEnablesUsedModelMasks()
    {
        var npcDef = RequiredDef("NpcParam.xml");
        var thinkDef = RequiredDef("NpcThinkParam.xml");

        var npcParam = new Param(npcDef);
        var existingNpc = new Param.Row(43540000, "Crucible Knight Old", npcParam);
        existingNpc["RetargetReferenceChrId"].Value.SetValue((short)4350);
        existingNpc["normalChangeTexChrId"].Value.SetValue((short)4350);
        existingNpc["normalChangeAnimChrId"].Value.SetValue((short)4350);
        for (int i = 0; i < 32; i++)
            existingNpc[$"modelDispMask{i}"].Value.SetValue((byte)0);
        npcParam.AddRow(existingNpc);

        var thinkParam = new Param(thinkDef);
        thinkParam.AddRow(new Param.Row(30100000, "Banished Knight", thinkParam));

        var dict = new Dictionary<string, Param>
        {
            ["NpcParam"] = npcParam,
            ["NpcThinkParam"] = thinkParam
        };

        ERCrossGameCharacterPortService.ScaffoldEnemyParams(
            dict,
            "c4354",
            43540000,
            43540000,
            ERCrossGameCharacterPortService.DefaultParamTemplates[1],
            usedModelMasks: [0, 2, 5]);

        Assert.Equal((short)-1, Convert.ToInt16(existingNpc["RetargetReferenceChrId"].Value.Value));
        Assert.Equal((short)-1, Convert.ToInt16(existingNpc["normalChangeTexChrId"].Value.Value));
        Assert.Equal((short)-1, Convert.ToInt16(existingNpc["normalChangeAnimChrId"].Value.Value));
        Assert.Equal((byte)1, Convert.ToByte(existingNpc["modelDispMask0"].Value.Value));
        Assert.Equal((byte)1, Convert.ToByte(existingNpc["modelDispMask2"].Value.Value));
        Assert.Equal((byte)1, Convert.ToByte(existingNpc["modelDispMask5"].Value.Value));
    }

    [Fact]
    public void CharacterPortService_RetargetsErBehBndAndSanitizesIkAndTwistProperties()
    {
        var ser = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018);

        var projRoot = new Havok.hk2018.hkRootLevelContainer();
        projRoot.m_namedVariants.Add(new Havok.hk2018.hkRootLevelContainer.NamedVariant
        {
            m_name = "hkbProjectData",
            m_className = "hkbProjectData",
            m_variant = new Havok.hk2018.hkbProjectData
            {
                m_stringData = new Havok.hk2018.hkbProjectStringData
                {
                    m_behaviorFilenames = [@"Behaviors\c3010.hkt", @"Behaviors\c9997.hkt"],
                    m_characterFilenames = [@"Characters\c3010.hkt"],
                    m_fullPathToSource = @"N:\GR\data\INTERROOT_win64\action\c3010\c3010.hkp"
                }
            }
        });

        var bwa = new Havok.hk2018.hkbBoneWeightArray { m_boneWeights = [1.0f, 0.5f, 0.25f] };
        var cd = new Havok.hk2018.hkbCharacterData
        {
            m_stringData = new Havok.hk2018.hkbCharacterStringData
            {
                m_name = "c3010",
                m_rigName = @"..\..\..\..\Model\chr\c3010\hkt\skeleton.hkt",
                m_behaviorFilename = @"Behaviors\c3010.hkt",
                m_luaFiles = ["c9997.hks", "modifier.hks", "c3010.hks"],
                m_characterPropertyNames = ["RefTwistNeckStart", "RefTwistEnable", "CultRagdollBoneIndex", "ExplessionlessFaceBoneWeightArrayCharProp"]
            },
            m_characterPropertyInfos =
            [
                new Havok.hk2018.hkbVariableInfo { m_type = Havok.hk2018.hkbVariableInfo.VariableType.VARIABLE_TYPE_INT16 },
                new Havok.hk2018.hkbVariableInfo { m_type = Havok.hk2018.hkbVariableInfo.VariableType.VARIABLE_TYPE_BOOL },
                new Havok.hk2018.hkbVariableInfo { m_type = Havok.hk2018.hkbVariableInfo.VariableType.VARIABLE_TYPE_INT16 },
                new Havok.hk2018.hkbVariableInfo { m_type = Havok.hk2018.hkbVariableInfo.VariableType.VARIABLE_TYPE_POINTER }
            ],
            m_characterPropertyValues = new Havok.hk2018.hkbVariableValueSet
            {
                m_wordVariableValues =
                [
                    new Havok.hk2018.hkbVariableValue { m_value = 77 },
                    new Havok.hk2018.hkbVariableValue { m_value = 1 },
                    new Havok.hk2018.hkbVariableValue { m_value = 12 },
                    new Havok.hk2018.hkbVariableValue { m_value = 0 }
                ],
                m_variantVariableValues = [bwa]
            },
            m_propertySheets =
            [
                new Havok.hk2018.hkbFootIkDriverInfo(),
                new Havok.hk2018.hkbHandIkDriverInfo(),
                new Havok.hk2018.hkbMirroredSkeletonInfo { m_bonePairMap = [0, 1, 2] }
            ]
        };
        var chrRoot = new Havok.hk2018.hkRootLevelContainer();
        chrRoot.m_namedVariants.Add(new Havok.hk2018.hkRootLevelContainer.NamedVariant
        {
            m_name = "hkbCharacterData",
            m_className = "hkbCharacterData",
            m_variant = cd
        });

        var bgRoot = new Havok.hk2018.hkRootLevelContainer();
        bgRoot.m_namedVariants.Add(new Havok.hk2018.hkRootLevelContainer.NamedVariant
        {
            m_name = "hkbBehaviorGraph",
            m_className = "hkbBehaviorGraph",
            m_variant = new Havok.hk2018.hkbBehaviorGraph { m_name = "c3010.hkb" }
        });

        var tmplBeh = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };
        tmplBeh.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000300, @"N:\GR\data\INTERROOT_win64\action\c3010\Export\c3010.hkx", ser.Write(projRoot)));
        tmplBeh.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000400, @"N:\GR\data\INTERROOT_win64\action\c3010\Export\Characters\c3010.hkx", ser.Write(chrRoot)));
        tmplBeh.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000500, @"N:\GR\data\INTERROOT_win64\action\c3010\Export\Behaviors\c3010.hkx", ser.Write(bgRoot)));
        tmplBeh.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000501, @"N:\GR\data\INTERROOT_win64\action\c3010\Export\Behaviors\c9997.hkx", new byte[] { 1, 2, 3, 4 }));

        var retargetedBytes = ERCrossGameCharacterPortService.BuildRetargetedErBehBnd(tmplBeh.Write(), "c3010", "c4354");
        using var outBeh = BND4.Read(retargetedBytes);

        var outChrFile = outBeh.Files.Single(f => f.ID == 7000400);
        Assert.Contains(@"c4354", outChrFile.Name);
        var outDoc = HavokFile.Read(outChrFile.Bytes.ToArray(), HavokProfile.ER);
        var outCd = Assert.IsType<Havok.hk2018.hkbCharacterData>(((Havok.hk2018.hkRootLevelContainer)outDoc.Root).m_namedVariants[0].m_variant);

        Assert.Equal("c4354", outCd.m_stringData!.m_name);
        Assert.Contains("c4354", outCd.m_stringData.m_rigName!);
        Assert.DoesNotContain(outCd.m_propertySheets, ps => ps is Havok.hk2018.hkbFootIkDriverInfo or Havok.hk2018.hkbHandIkDriverInfo);
        var mirrored = Assert.IsType<Havok.hk2018.hkbMirroredSkeletonInfo>(Assert.Single(outCd.m_propertySheets));
        Assert.Empty(mirrored.m_bonePairMap);
        Assert.Equal(-1, outCd.m_characterPropertyValues!.m_wordVariableValues[0].m_value);
        Assert.Equal(0, outCd.m_characterPropertyValues.m_wordVariableValues[1].m_value);
        Assert.Equal(-1, outCd.m_characterPropertyValues.m_wordVariableValues[2].m_value);
        var outBwa = Assert.IsType<Havok.hk2018.hkbBoneWeightArray>(outCd.m_characterPropertyValues.m_variantVariableValues[0]);
        Assert.Empty(outBwa.m_boneWeights);

        var outBgDoc = HavokFile.Read(outBeh.Files.Single(f => f.ID == 7000500).Bytes.ToArray(), HavokProfile.ER);
        var outBg = Assert.IsType<Havok.hk2018.hkbBehaviorGraph>(((Havok.hk2018.hkRootLevelContainer)outBgDoc.Root).m_namedVariants[0].m_variant);
        Assert.Equal("c4354.hkb", outBg.m_name);
    }

    [Fact]
    public void PackErChrTexBnd_AppendsLowLodSuffixWithoutMutatingSourceTextures()
    {
        var dds = new DDS
        {
            dwFlags = DDS.DDSD.CAPS | DDS.DDSD.HEIGHT | DDS.DDSD.WIDTH | DDS.DDSD.PIXELFORMAT,
            dwHeight = 4,
            dwWidth = 4,
            dwPitchOrLinearSize = 8,
            dwMipMapCount = 1,
            ddspf = new DDS.PIXELFORMAT { dwFlags = DDS.DDPF.FOURCC, dwFourCC = "DXT1" },
            dwCaps = DDS.DDSCAPS.TEXTURE
        };
        var ddsBytes = dds.Write(new byte[8]);

        var tpf = new TPF { Platform = TPF.TPFPlatform.PC, Compression = DCX.Type.None };
        tpf.Textures.Add(new TPF.Texture(TPF.TPFPlatform.PC) { Name = "c3060_a", Format = 0, Bytes = ddsBytes });
        tpf.Textures.Add(new TPF.Texture(TPF.TPFPlatform.PC) { Name = "c3060_e", Format = 0, Bytes = ddsBytes });

        var list = new List<(string Name, TPF Tpf)> { ("c3060.tpf", tpf) };
        var hiBytes = ERCrossGameFlverMaterialConverter.PackErChrTexBnd("c8500", list, "h");
        var loBytes = ERCrossGameFlverMaterialConverter.PackErChrTexBnd("c8500", list, "l");

        using var hiBnd = BND4.Read(hiBytes);
        using var loBnd = BND4.Read(loBytes);
        var hiTpf = TPF.Read(hiBnd.Files[0].Bytes.ToArray());
        var loTpf = TPF.Read(loBnd.Files[0].Bytes.ToArray());

        Assert.Equal(["c3060_a", "c3060_e"], hiTpf.Textures.Select(t => t.Name).ToArray());
        Assert.Equal(["c3060_a_l", "c3060_e_l"], loTpf.Textures.Select(t => t.Name).ToArray());
        Assert.Equal("c3060_a", tpf.Textures[0].Name);
    }

    [Fact]
    public void CharacterPhysicsBuilder_BuildsValidErHavok2018RagdollAndAutoBodyMetrics()
    {
        var flver = new FLVER2();
        flver.Nodes.Add(new FLVER.Node { Name = "Master", ParentIndex = -1 });
        flver.Nodes.Add(new FLVER.Node { Name = "Pelvis", ParentIndex = 0, Translation = new(0, 2.5f, 0) });
        flver.Nodes.Add(new FLVER.Node { Name = "Spine", ParentIndex = 1, Translation = new(0, 1.0f, 0) });
        flver.Nodes.Add(new FLVER.Node { Name = "Head", ParentIndex = 2, Translation = new(0, 1.5f, 0) });
        flver.Nodes.Add(new FLVER.Node { Name = "L_Thigh", ParentIndex = 1, Translation = new(0.6f, -0.2f, 0) });
        flver.Nodes.Add(new FLVER.Node { Name = "L_Calf", ParentIndex = 4, Translation = new(0, -1.2f, 0) });
        flver.Dummies.Add(new FLVER.Dummy { ReferenceID = 220, AttachBoneIndex = 2 });

        var mesh = new FLVER2.Mesh { UseBoneWeights = true };
        var bi1 = new FLVER.VertexBoneIndices();
        bi1[0] = 1;
        var bi3 = new FLVER.VertexBoneIndices();
        bi3[0] = 3;
        var bw1 = new FLVER.VertexBoneWeights();
        bw1[0] = 1f;
        for (int i = 0; i < 6; i++)
        {
            mesh.Vertices.Add(new FLVER.Vertex(0, 0, 0) { Position = new(-1.8f, 0f, -1.5f), BoneIndices = bi1, BoneWeights = bw1 });
            mesh.Vertices.Add(new FLVER.Vertex(0, 0, 0) { Position = new(1.8f, 6.2f, 1.5f), BoneIndices = bi3, BoneWeights = bw1 });
        }
        flver.Meshes.Add(mesh);

        var skel = new Havok.hk2018.hkaSkeleton
        {
            m_name = "c8500",
            m_parentIndices = [-1, 0, 1, 2, 1, 4],
            m_bones =
            [
                new Havok.hk2018.hkaBone { m_name = "Master" },
                new Havok.hk2018.hkaBone { m_name = "Pelvis" },
                new Havok.hk2018.hkaBone { m_name = "Spine" },
                new Havok.hk2018.hkaBone { m_name = "Head" },
                new Havok.hk2018.hkaBone { m_name = "L_Thigh" },
                new Havok.hk2018.hkaBone { m_name = "L_Calf" }
            ],
            m_referencePose =
            [
                new Havok.hk2018.hkQsTransform { m_translation = Vector4.Zero, m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new Havok.hk2018.hkQsTransform { m_translation = new(0, 2.5f, 0, 0), m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new Havok.hk2018.hkQsTransform { m_translation = new(0, 1.0f, 0, 0), m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new Havok.hk2018.hkQsTransform { m_translation = new(0, 1.5f, 0, 0), m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new Havok.hk2018.hkQsTransform { m_translation = new(0.6f, -0.2f, 0, 0), m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new Havok.hk2018.hkQsTransform { m_translation = new(0, -1.2f, 0, 0), m_rotation = Quaternion.Identity, m_scale = Vector4.One }
            ]
        };

        var metrics = ERCharacterPhysicsBuilder.ComputeCharacterBodyMetrics(flver);
        Assert.Equal((short)220, metrics.LockGazePoint0);
        Assert.True(metrics.HitHeight > 4.5f);
        Assert.True(metrics.HitRadius >= 1.5f);
        Assert.Equal((byte)80, metrics.LockDist);

        var hkxBytes = ERCharacterPhysicsBuilder.BuildErCharacterPhysicsHkx(skel, flver);
        var doc = HavokFile.Read(hkxBytes, HavokProfile.ER);
        var root = Assert.IsType<Havok.hk2018.hkRootLevelContainer>(doc.Root);
        Assert.Equal(5, root.m_namedVariants.Count);
        var ac = Assert.IsType<Havok.hk2018.hkaAnimationContainer>(root.m_namedVariants[0].m_variant);
        var psd = Assert.IsType<Havok.hk2018.hknpPhysicsSceneData>(root.m_namedVariants[1].m_variant);
        var rd = Assert.IsType<Havok.hk2018.hknpRagdollData>(root.m_namedVariants[2].m_variant);
        Assert.Equal("Master", ac.m_skeletons[0].m_name);
        Assert.Equal("Ragdoll_Pelvis001", ac.m_skeletons[1].m_name);
        Assert.True(psd.m_systemDatas[0].m_bodyCinfos.Count >= 5);
        Assert.All(psd.m_systemDatas[0].m_bodyCinfos, b => Assert.IsType<Havok.hk2018.hknpCapsuleShape>(b.m_shape));
        Assert.Equal(psd.m_systemDatas[0].m_bodyCinfos.Count, rd.m_boneToBodyMap.Count);
    }

    [Fact]
    public void LuaAndParams_BuildLua50BattleGoalAndScaffoldsBehaviorAndAtkRows()
    {
        var lua = ERLuaScriptService.BuildErBattleGoalScript(850000, "c8500_Battle", [3000, 3001, 3005], 5.5f);
        Assert.Contains("RegisterTableGoal(850000, \"c8500_Battle\")", lua, StringComparison.Ordinal);
        Assert.Contains("REGISTER_GOAL_NO_SUB_GOAL(850000, true)", lua, StringComparison.Ordinal);
        Assert.DoesNotContain("#", lua, StringComparison.Ordinal);
        Assert.Empty(ERLuaScriptService.ValidateLuaSyntax(lua).Where(d => d.Severity == "Error"));

        using var luaBnd = BND4.Read(ERLuaScriptService.BuildErBattleLuaBnd(850000, lua));
        Assert.Equal(2, luaBnd.Files.Count);
        var gnl = LUAGNL.Read(luaBnd.Files[1].Bytes.ToArray());
        Assert.True(gnl.LongFormat);

        var npcParam = new Param(RequiredDef("NpcParam.xml"));
        var thinkParam = new Param(RequiredDef("NpcThinkParam.xml"));
        var behParam = new Param(RequiredDef("BehaviorParam.xml"));
        var atkParam = new Param(RequiredDef("AtkParam.xml"));

        npcParam.AddRow(new Param.Row(30100000, "Banished", npcParam));
        var tmplThink = new Param.Row(30100000, "Banished AI", thinkParam);
        tmplThink["enableWeaponOnOff"].Value.SetValue((byte)1);
        tmplThink["weaponOffAnimId"].Value.SetValue(20000);
        thinkParam.AddRow(tmplThink);

        var tmplBeh = new Param.Row(230100100, "Banished Beh", behParam);
        tmplBeh["refType"].Value.SetValue((byte)0);
        behParam.AddRow(tmplBeh);
        var tmplAtk = new Param.Row(3010100, "Banished Atk", atkParam);
        tmplAtk["hit0_Radius"].Value.SetValue(0.8f);
        atkParam.AddRow(tmplAtk);

        var dict = new Dictionary<string, Param>
        {
            ["NpcParam"] = npcParam,
            ["NpcThinkParam"] = thinkParam,
            ["BehaviorParam"] = behParam,
            ["AtkParam_Npc"] = atkParam
        };
        var metrics = new ERCharacterBodyMetrics(Vector3.Zero, new(4, 6.5f, 4), 5.5f, 2.0f, 5.2f, 1.7f, 220, -1, 80, 2, 6.2f);

        ERCrossGameCharacterPortService.ScaffoldEnemyParams(
            dict,
            "c8500",
            85000000,
            85000000,
            ERCrossGameCharacterPortService.DefaultParamTemplates[1],
            usedModelMasks: [0],
            bodyMetrics: metrics,
            taeAttackJudgeIds: [10, 20],
            battleGoalIdOverride: 850000);

        var outNpc = npcParam.Rows.Single(r => r.ID == 85000000);
        Assert.Equal(85000, Convert.ToInt32(outNpc["behaviorVariationId"].Value.Value));
        Assert.Equal(5.5f, Convert.ToSingle(outNpc["hitHeight"].Value.Value));
        Assert.Equal(2.0f, Convert.ToSingle(outNpc["hitRadius"].Value.Value));
        Assert.Equal((short)220, Convert.ToInt16(outNpc["lockGazePoint0"].Value.Value));
        Assert.Equal(5400, Convert.ToInt32(outNpc["spEffectID0"].Value.Value));

        var outThink = thinkParam.Rows.Single(r => r.ID == 85000000);
        Assert.Equal(10000, Convert.ToInt32(outThink["logicId"].Value.Value));
        Assert.Equal(850000, Convert.ToInt32(outThink["battleGoalID"].Value.Value));
        Assert.Equal((byte)0, Convert.ToByte(outThink["enableWeaponOnOff"].Value.Value));
        Assert.Equal(-1, Convert.ToInt32(outThink["weaponOffAnimId"].Value.Value));

        var outBeh10 = behParam.Rows.Single(r => r.ID == 285000010);
        Assert.Equal(85000, Convert.ToInt32(outBeh10["variationId"].Value.Value));
        Assert.Equal(10, Convert.ToInt32(outBeh10["behaviorJudgeId"].Value.Value));
        Assert.Equal(8500010, Convert.ToInt32(outBeh10["refId"].Value.Value));
        Assert.Contains(atkParam.Rows, r => r.ID == 8500010);
        Assert.Contains(atkParam.Rows, r => r.ID == 8500020);
    }

    [Fact]
    public void SeparateIdAllocationAndGuards_SkipOccupiedVanillaAndProjectIdsAndProtectOverwrite()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "SmithboxSepIdTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var vanillaDir = Path.Combine(tempRoot, "Vanilla");
            var projDir = Path.Combine(tempRoot, "Project");
            var srcDir = Path.Combine(tempRoot, "Source");
            Directory.CreateDirectory(Path.Combine(vanillaDir, "chr"));
            Directory.CreateDirectory(Path.Combine(projDir, "chr"));
            Directory.CreateDirectory(Path.Combine(projDir, "script"));
            Directory.CreateDirectory(Path.Combine(srcDir, "chr"));

            File.WriteAllBytes(Path.Combine(vanillaDir, "chr", "c8500.chrbnd.dcx"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(projDir, "chr", "c8501.chrbnd.dcx"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(projDir, "script", "850200_battle.luabnd.dcx"), [1, 2, 3]);

            var project = new ProjectEntry();
            project.Locator = new ProjectFileLocator(project);
            project.VFS = new ProjectVFS(project)
            {
                VanillaFS = new RealVirtualFileSystem(vanillaDir, true),
                ProjectFS = new RealVirtualFileSystem(projDir, false)
            };

            var alloc = ERCrossGameCharacterPortService.AllocateNextFreeCustomChrId(project, 8500);
            Assert.Equal("c8503", alloc.ChrId);
            Assert.Equal(85030000, alloc.NpcParamId);
            Assert.Equal(85030000, alloc.ThinkParamId);
            Assert.Equal(850300, alloc.BattleGoalId);
            Assert.Equal(85030, alloc.BehaviorVariationId);

            // Refuses to replace vanilla ER character (c8500 in VanillaFS)
            var vanillaBlocked = ERCrossGameCharacterPortService.PortEnemyToEldenRing(project, new ERCharacterPortRequest
            {
                SourceGame = ERPortSourceGame.DS3,
                SourceDirectory = srcDir,
                SourceChrId = "c3060",
                TargetChrId = "c8500",
                TargetNpcParamId = 85000000,
                TargetThinkParamId = 85000000
            });
            Assert.False(vanillaBlocked.Success);
            Assert.Contains("vanilla", vanillaBlocked.Error, StringComparison.OrdinalIgnoreCase);

            // Refuses to overwrite existing ported character (c8501 in ProjectFS) unless AllowOverwriteExistingId=true
            var overwriteBlocked = ERCrossGameCharacterPortService.PortEnemyToEldenRing(project, new ERCharacterPortRequest
            {
                SourceGame = ERPortSourceGame.DS3,
                SourceDirectory = srcDir,
                SourceChrId = "c3060",
                TargetChrId = "c8501",
                TargetNpcParamId = 85010000,
                TargetThinkParamId = 85010000,
                AllowOverwriteExistingId = false
            });
            Assert.False(overwriteBlocked.Success);
            Assert.Contains("already exists", overwriteBlocked.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void BuildRetargetedErBehBnd_DedicatedHksPointsLuaFilesToCustomChrHks()
    {
        var ser = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018);

        var cdRoot = new Havok.hk2018.hkRootLevelContainer();
        cdRoot.m_namedVariants.Add(new Havok.hk2018.hkRootLevelContainer.NamedVariant
        {
            m_name = "hkbCharacterData",
            m_className = "hkbCharacterData",
            m_variant = new Havok.hk2018.hkbCharacterData
            {
                m_stringData = new Havok.hk2018.hkbCharacterStringData
                {
                    m_name = "c3010",
                    m_luaFiles = ["c9997.hks", "modifier.hks", "c3010.hks"]
                }
            }
        });

        using var tmplBeh = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };
        tmplBeh.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000400, @"N:\GR\data\INTERROOT_win64\action\c3010\Export\Characters\c3010.hkx", ser.Write(cdRoot)));

        var outBytes = ERCrossGameCharacterPortService.BuildRetargetedErBehBnd(tmplBeh.Write(), "c3010", "c8503", useDedicatedDstHks: true);
        using var outBeh = BND4.Read(outBytes);
        var doc = HavokFile.Read(outBeh.Files.Single(f => f.ID == 7000400).Bytes.ToArray(), HavokProfile.ER);
        var cd = Assert.IsType<Havok.hk2018.hkbCharacterData>(((Havok.hk2018.hkRootLevelContainer)doc.Root).m_namedVariants[0].m_variant);
        Assert.Equal(["c9997.hks", "modifier.hks", "c8503.hks"], cd.m_stringData!.m_luaFiles);
    }

    [Fact]
    public void AttackScriptService_InjectsAndRemovesBulletEventsAndGeneratesLua50Snippets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "SmithboxAtkCustTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "chr"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "script"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "action", "script"));

            // Create c8500.chrbnd.dcx with dummy poly 220
            var flver = new FLVER2
            {
                Header = { Version = 0x2001A, Unicode = true },
                Skeletons = new FLVER2.SkeletonSet()
            };
            flver.Dummies.Add(new FLVER.Dummy { ReferenceID = 220 });
            using (var cb = new BND4 { Version = "07D7R6", Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression, Unicode = true, Extended = 4, Compression = ERWorldCreatorConstants.ErDcxType })
            {
                cb.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, @"N:\GR\data\INTERROOT_win64\chr\c8500\c8500.flver", flver.Write(DCX.Type.None)));
                File.WriteAllBytes(Path.Combine(tempRoot, "chr", "c8500.chrbnd.dcx"), cb.Write());
            }

            // Create c8500.anibnd.dcx with anim 3005 (melee EventType=1 judge=30)
            var tae = new TAE
            {
                Format = TAE.TAEFormat.SDT,
                ID = 208500,
                EventBank = 36,
                Flags = [1, 0, 1, 2, 2, 1, 1, 1],
                Animations =
                [
                    new TAE.Animation(3005, new TAE.Animation.AnimMiniHeader.Standard(), "a000_003005.hkt")
                    {
                        Events = [new TAE.Event(1.0f, 1.3f, 1, 0, new byte[24], false)],
                        EventGroups = [new TAE.EventGroup(1)]
                    }
                ]
            };
            using (var ab = new BND4 { Version = "07D7R6", Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression, Unicode = true, Extended = 4, Compression = ERWorldCreatorConstants.ErDcxType })
            {
                ab.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 3000000, @"N:\GR\data\INTERROOT_win64\chr\c8500\tae\c8500.tae", tae.Write(DCX.Type.None)));
                File.WriteAllBytes(Path.Combine(tempRoot, "chr", "c8500.anibnd.dcx"), ab.Write());
            }

            var project = new ProjectEntry();
            project.Locator = new ProjectFileLocator(project);
            project.VFS = new ProjectVFS(project)
            {
                ProjectFS = new RealVirtualFileSystem(tempRoot, false)
            };

            var chrs = ERCharacterAttackScriptService.ListPortedProjectCharacters(project);
            Assert.Equal(["c8500"], chrs);

            var (okAdd, msgAdd, judgeId) = ERCharacterAttackScriptService.AddAttackBulletEvent(
                project, "c8500", 3005, 0.8f, 1.4f, 220, 4500110);
            Assert.True(okAdd, msgAdd);
            Assert.Equal(500, judgeId);

            var profile = ERCharacterAttackScriptService.InspectPortedCharacter(project, "c8500");
            Assert.Equal([220], profile.DummyPolyIds);
            var anim3005 = Assert.Single(profile.AttackAnims, a => a.AnimId == 3005);
            Assert.Equal(1, anim3005.MeleeHitCount);
            var addedBullet = Assert.Single(anim3005.BulletEvents);
            Assert.Equal(220, addedBullet.DummyPolyId);
            Assert.Equal(500, addedBullet.BehaviorJudgeId);

            // Verify raw 32-byte ER EventType 2 payload
            using (var abRead = BND4.Read(File.ReadAllBytes(Path.Combine(tempRoot, "chr", "c8500.anibnd.dcx"))))
            {
                var taeRead = TAE.Read(abRead.Files[0].Bytes.ToArray());
                var ev2 = Assert.Single(taeRead.Animations[0].Events, e => e.Type == 2);
                var payload = ev2.GetParameterBytes(false);
                Assert.Equal(32, payload.Length);
                Assert.Equal(220, BitConverter.ToInt32(payload, 0));
                Assert.Equal(500, BitConverter.ToInt32(payload, 8));
                Assert.Equal(0x00FFFFFF, BitConverter.ToInt32(payload, 16));
            }

            var (okRem, msgRem) = ERCharacterAttackScriptService.RemoveAttackBulletEvent(project, "c8500", 3005, 0);
            Assert.True(okRem, msgRem);
            var afterRem = ERCharacterAttackScriptService.InspectPortedCharacter(project, "c8500");
            Assert.Empty(afterRem.AttackAnims.Single(a => a.AnimId == 3005).BulletEvents);

            // Verify Lua 5.0 snippets have 0 syntax errors and no '#' operator
            var rangeSnippet = "Goal.Activate = function(arg0, arg1, goal)\n" + ERCharacterAttackScriptService.BuildRangedAttackAiSnippet(3005) + "\nend\n";
            var p2Snippet = "Goal.Activate = function(arg0, arg1, goal)\n" + ERCharacterAttackScriptService.BuildPhase2HpThresholdSnippet(3012) + "\nend\n";
            Assert.DoesNotContain("#", rangeSnippet, StringComparison.Ordinal);
            Assert.DoesNotContain("#", p2Snippet, StringComparison.Ordinal);
            Assert.Empty(ERLuaScriptService.ValidateLuaSyntax(rangeSnippet).Where(d => d.Severity == "Error"));
            Assert.Empty(ERLuaScriptService.ValidateLuaSyntax(p2Snippet).Where(d => d.Severity == "Error"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
