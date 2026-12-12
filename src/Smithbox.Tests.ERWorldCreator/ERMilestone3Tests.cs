using Havok;
using Havok.Files;
using Havok.hk2018;
using SoulsFormats;
using StudioCore.Editors.Common;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone3Tests
{
    [Fact]
    public void ExtractWalkableNavmesh_FiltersSteepWallsAndKeepsWalkableFloors()
    {
        var input = new List<(Vector3 A, Vector3 B, Vector3 C)>
        {
            // Flat floor quad at Y=0 (+Y normal)
            (new(0, 0, 0), new(0, 0, 4), new(4, 0, 4)),
            (new(0, 0, 0), new(4, 0, 4), new(4, 0, 0)),
            // Gentle ~14 deg ramp (+Y dominated normal)
            (new(4, 0, 0), new(4, 0, 4), new(8, 1, 4)),
            // Vertical wall (normal.Y = 0 -> rejected)
            (new(0, 0, 0), new(4, 0, 0), new(4, 5, 0)),
            // Degenerate zero-area triangle (rejected)
            (new(1, 0, 1), new(1, 0, 1), new(2, 0, 1))
        };

        var result = ERNavmeshGenerator.ExtractWalkableNavmesh(input, new ERNavmeshBuildOptions
        {
            MaxSlopeDegrees = 42.0f,
            MaxStepHeight = 0.6f,
            AgentRadius = 0.45f
        });

        Assert.True(result.Success, result.Error);
        Assert.Equal(3, result.Triangles.Count);
        Assert.Equal(1, result.RejectedSlopeCount);
        Assert.Equal(1, result.RejectedDegenerateCount);
        Assert.True(result.Adjacency.Count >= 1);
    }

    [Fact]
    public void BuildNvaAndNvmHktBnd_RoundTripsValidEldenRingNavmesh()
    {
        var input = new List<(Vector3 A, Vector3 B, Vector3 C)>
        {
            (new(-8, 0, -8), new(-8, 0, 8), new(8, 0, 8)),
            (new(-8, 0, -8), new(8, 0, 8), new(8, 0, -8))
        };

        var nav = ERNavmeshGenerator.ExtractWalkableNavmesh(input);
        Assert.True(nav.Success, nav.Error);

        var nva = ERNavmeshGenerator.BuildNva("m01_00_00_00", nav, modelId: 100);
        var roundTrippedNva = NVA.Read(nva.Write());
        Assert.Equal(NVA.NVAVersion.EldenRing, roundTrippedNva.Version);
        Assert.Equal(2, roundTrippedNva.Navmeshes.Count);
        Assert.All(roundTrippedNva.Navmeshes, e => Assert.Equal(2, e.FaceCount));

        var nvmBytes = ERNavmeshGenerator.BuildNvmHktBnd("m01_00_00_00", nav, modelId: 100);
        using var bnd = BND4.Read(nvmBytes);
        Assert.Equal(2, bnd.Files.Count);
        Assert.Contains(bnd.Files, f => f.Name.EndsWith("n01_00_00_00_000100.hkx"));
        Assert.Contains(bnd.Files, f => f.Name.EndsWith("o01_00_00_00_000100.hkx"));

        var rawHkx = DCX.Is(bnd.Files[0].Bytes) ? DCX.Decompress(bnd.Files[0].Bytes).ToArray() : bnd.Files[0].Bytes.ToArray();
        var doc = HavokFile.Read(rawHkx, HavokProfile.ER);
        var mesh = doc.ObjectsOf<hkaiNavMesh>().Single();
        Assert.Equal(2, mesh.m_faces.Count);
        Assert.Equal(6, mesh.m_edges.Count);
    }

    [Fact]
    public void EnemyImporter_RegistersModelAssignsUniqueEntityIdsAndWiresCollision()
    {
        var msb = new MSBE();
        msb.Parts.Collisions.Add(new MSBE.Part.Collision { Name = "h000100_0000", ModelName = "h000100" });

        var preset = EREnemyImporterService.DefaultEnemyPresets[0];
        var p1 = EREnemyImporterService.BuildEnemyPart(msb, "m01_00_00_00", new EREnemyPlacementRequest
        {
            ChrId = preset.ChrId,
            NpcParamId = preset.NpcParamId,
            ThinkParamId = preset.ThinkParamId,
            Position = new(3, 0, 5)
        }, out uint eid1);

        var p2 = EREnemyImporterService.BuildEnemyPart(msb, "m01_00_00_00", new EREnemyPlacementRequest
        {
            ChrId = preset.ChrId,
            NpcParamId = preset.NpcParamId,
            ThinkParamId = preset.ThinkParamId,
            Position = new(6, 0, 5)
        }, out uint eid2);

        Assert.Single(msb.Models.Enemies);
        Assert.Equal(2, msb.Parts.Enemies.Count);
        Assert.NotEqual(eid1, eid2);
        Assert.Equal("h000100_0000", p1.CollisionPartName);
        Assert.Equal(preset.NpcParamId, p1.NPCParamID);
        Assert.Equal(preset.ThinkParamId, p1.ThinkParamID);
        Assert.Equal(0xFFFFFFFFu, p1.DisplayDataStruct.DrawGroups[0]);
        Assert.Equal(0xFFFFFFFFu, p1.DisplayDataStruct.AltDisplayGroupsMask[0]);
    }

    [Fact]
    public void GrassFloorSpec_SubdividesLargeFloorWithVanillaLimgraveGrassMatxml()
    {
        var spec = ERCustomShapeBuilder.CreateStarterFloorSpec(64.0f, 1.0f, 64.0f);
        var flver = ERCustomShapeBuilder.BuildFlver2("m01_00_00_00_000100", spec);

        Assert.Single(flver.Materials);
        Assert.Equal(@"N:\GR\data\Material\mtd\Map_m60_00\matxml\AEG100_017.matxml", flver.Materials[0].MTD);
        Assert.Contains(flver.Materials[0].Textures, t => t.Path.EndsWith("AET000_003_a.tif"));
        Assert.Contains(flver.Materials[0].Textures, t => t.Path.EndsWith("AET000_003_n.tif"));
        // 64x64 subdivided into 8x8 top & bottom quads (> 2 triangles)
        Assert.True(flver.Meshes[0].Vertices.Count > 24);
        // Verify ER FLVER2 Mesh.BoundingBox uses OBB format (Min=HalfExtents>0, Max=Rotation=0, Unk=Center)
        Assert.NotNull(flver.Meshes[0].BoundingBox);
        Assert.Equal(new Vector3(32.0f, 0.5f, 32.0f), flver.Meshes[0].BoundingBox.Min);
        Assert.Equal(Vector3.Zero, flver.Meshes[0].BoundingBox.Max);
        Assert.Equal(new Vector3(0.0f, -0.5f, 0.0f), flver.Meshes[0].BoundingBox.Unk);
    }

    [Fact]
    public void GrassFloorSpec_LargeFloorTilesSmallWithoutUvClamping()
    {
        var spec = ERCustomShapeBuilder.CreateStarterFloorSpec(256.0f, 1.0f, 256.0f);
        Assert.Equal(0.55f, spec.UvScale, 3);

        var raw = ERCustomShapeBuilder.BuildFlver2("m01_00_00_00_000100", spec);
        var flver = FLVER2.Read(raw.Write());
        var mesh = flver.Meshes[0];

        Assert.All(mesh.Vertices, v =>
        {
            Assert.InRange(v.UVs[0].X, 0.0f, 12.0f);
            Assert.InRange(v.UVs[0].Y, 0.0f, 12.0f);
        });

        // Verify top-face horizontal edges preserve 0.55 repeats/meter (not squished to 15/256 = 0.058).
        var indices = mesh.FaceSets[0].Indices;
        var ratios = new List<float>();
        for (int i = 0; i < indices.Count; i += 3)
        {
            var a = mesh.Vertices[indices[i]];
            var b = mesh.Vertices[indices[i + 1]];
            var c = mesh.Vertices[indices[i + 2]];
            if (a.Normal.Y < 0.9f)
                continue;

            var pairs = new[] { (a, b), (b, c), (c, a) };
            foreach (var (p0, p1) in pairs)
            {
                float dx = MathF.Abs(p1.Position.X - p0.Position.X);
                float dz = MathF.Abs(p1.Position.Z - p0.Position.Z);
                if (dx > 1.0f && dz < 0.01f)
                    ratios.Add(MathF.Abs(p1.UVs[0].X - p0.UVs[0].X) / dx);
            }
        }

        Assert.NotEmpty(ratios);
        Assert.All(ratios, r => Assert.InRange(r, 0.53f, 0.57f));
    }

    [Fact]
    public void RetileFlverUvsForWorldScale_FixesStretchedScaledFloor()
    {
        var spec = ERCustomShapeBuilder.CreateStarterFloorSpec(64.0f, 1.0f, 64.0f);
        var flver = ERCustomShapeBuilder.BuildFlver2("m01_00_00_00_000100", spec);
        var scale = new Vector3(14.46f, 1.0f, 14.35f);

        int retiledTris = ERCustomShapeBuilder.RetileFlverUvsForWorldScale(flver, scale, 0.55f);
        Assert.True(retiledTris > 100);

        var reloaded = FLVER2.Read(flver.Write());
        var mesh = reloaded.Meshes[0];

        Assert.All(mesh.Vertices, v =>
        {
            Assert.InRange(v.UVs[0].X, 0.0f, 12.0f);
            Assert.InRange(v.UVs[0].Y, 0.0f, 12.0f);
        });

        var indices = mesh.FaceSets[0].Indices;
        var worldRatios = new List<float>();
        for (int i = 0; i < indices.Count; i += 3)
        {
            var a = mesh.Vertices[indices[i]];
            var b = mesh.Vertices[indices[i + 1]];
            var c = mesh.Vertices[indices[i + 2]];
            var crossY = MathF.Abs(Vector3.Cross(c.Position - a.Position, b.Position - a.Position).Y);
            if (crossY < 0.01f)
                continue;

            var pairs = new[] { (a, b), (b, c), (c, a) };
            foreach (var (p0, p1) in pairs)
            {
                float dWorldX = MathF.Abs((p1.Position.X - p0.Position.X) * scale.X);
                float dWorldZ = MathF.Abs((p1.Position.Z - p0.Position.Z) * scale.Z);
                if (dWorldX > 1.0f && dWorldZ < 0.05f)
                    worldRatios.Add(MathF.Abs(p1.UVs[0].X - p0.UVs[0].X) / dWorldX);
            }
        }

        Assert.NotEmpty(worldRatios);
        Assert.All(worldRatios, r => Assert.InRange(r, 0.53f, 0.57f));
    }

    [Fact]
    public void RetileFlverUvsForWorldScale_HugeScaledFloorChunksInto16BitSafeMeshes()
    {
        var spec = ERCustomShapeBuilder.CreateStarterFloorSpec(64.0f, 1.0f, 64.0f);
        var flver = ERCustomShapeBuilder.BuildFlver2("m01_00_00_00_000100", spec);
        var hugeScale = new Vector3(26.650276f, 1.0f, 25.950872f);

        int retiledTris = ERCustomShapeBuilder.RetileFlverUvsForWorldScale(flver, hugeScale, 0.55f);
        Assert.True(retiledTris > 1000);

        var reloaded = FLVER2.Read(flver.Write());
        Assert.True(reloaded.Meshes.Count >= 1);
        Assert.All(reloaded.Meshes, m =>
        {
            Assert.True(m.Vertices.Count <= 60000, $"Expected 16-bit safe vertex count <= 60000, got {m.Vertices.Count}.");
            Assert.NotNull(m.BoundingBox);
            Assert.True(m.BoundingBox.Min.X > 0.0f && m.BoundingBox.Min.Y > 0.0f && m.BoundingBox.Min.Z > 0.0f,
                $"Expected positive OBB half-extents, got {m.BoundingBox.Min}");
            Assert.Equal(Vector3.Zero, m.BoundingBox.Max);
            Assert.InRange(m.BoundingBox.Unk.X, -32.0f, 32.0f);
            Assert.InRange(m.BoundingBox.Unk.Z, -32.0f, 32.0f);
            Assert.All(m.Vertices, v =>
            {
                Assert.InRange(v.UVs[0].X, 0.0f, 12.0f);
                Assert.InRange(v.UVs[0].Y, 0.0f, 12.0f);
            });
        });
    }

    [Fact]
    public void BuildWorldScaledFloorFlver2_BuildsSingleMeshWithObbAndExactWorldTiling()
    {
        var spec = ERCustomShapeBuilder.CreateStarterFloorSpec(64.0f, 1.0f, 64.0f);
        var hugeScale = new Vector3(26.650276f, 1.0f, 25.950872f);

        var flver = ERCustomShapeBuilder.BuildWorldScaledFloorFlver2("m01_00_00_00_000100", spec, hugeScale);
        var reloaded = FLVER2.Read(flver.Write(DCX.Type.None));

        Assert.Equal((byte)2, reloaded.Header.Unk5D);
        var mesh = Assert.Single(reloaded.Meshes);
        Assert.True(mesh.Vertices.Count <= 60000, $"Expected <= 60000 verts, got {mesh.Vertices.Count}.");
        Assert.NotNull(mesh.BoundingBox);
        Assert.Equal(new Vector3(32.0f, 0.5f, 32.0f), mesh.BoundingBox.Min);
        Assert.Equal(Vector3.Zero, mesh.BoundingBox.Max);
        Assert.Equal(new Vector3(0.0f, -0.5f, 0.0f), mesh.BoundingBox.Unk);

        Assert.All(mesh.Vertices, v =>
        {
            Assert.InRange(v.UVs[0].X, 0.0f, 15.0f);
            Assert.InRange(v.UVs[0].Y, 0.0f, 15.0f);
        });

        var indices = mesh.FaceSets[0].Indices;
        var worldRates = new List<float>();
        for (int i = 0; i < indices.Count; i += 3)
        {
            var a = mesh.Vertices[indices[i]];
            var b = mesh.Vertices[indices[i + 1]];
            var c = mesh.Vertices[indices[i + 2]];
            var crossY = MathF.Abs(Vector3.Cross(c.Position - a.Position, b.Position - a.Position).Y);
            if (crossY < 0.01f)
                continue;

            foreach (var (p0, p1) in new[] { (a, b), (b, c), (c, a) })
            {
                float dx = MathF.Abs((p1.Position.X - p0.Position.X) * hugeScale.X);
                float dz = MathF.Abs((p1.Position.Z - p0.Position.Z) * hugeScale.Z);
                if (dx > 1.0f && dz < 0.05f)
                    worldRates.Add(MathF.Abs(p1.UVs[0].X - p0.UVs[0].X) / dx);
            }
        }

        Assert.NotEmpty(worldRates);
        Assert.All(worldRates, r => Assert.InRange(r, 0.54f, 0.56f));
    }

    [Fact]
    public void EnemyCatalog_HasExpandedCuratedPresetsAndFullErCatalog()
    {
        var curated = EREnemyImporterService.DefaultEnemyPresets;
        Assert.True(curated.Length >= 50, $"Expected >= 50 curated presets, got {curated.Length}.");

        foreach (var cat in new[] { "Mob", "Soldier", "Elite", "Beast", "Boss", "DLC" })
        {
            Assert.Contains(curated, p => p.Category == cat);
        }

        Assert.All(curated, p =>
        {
            Assert.StartsWith("c", p.ChrId);
            Assert.True(p.NpcParamId > 0);
            Assert.True(p.ThinkParamId > 0);
        });

        var full = EREnemyImporterService.BuildFullEnemyCatalog();
        Assert.True(full.Count > 100, $"Expected > 100 enemies in full catalog, got {full.Count}.");
    }

    [Fact]
    public void EnemyDefaultsAndAppearanceProperties_PreventInvalidTalkAndRefreshModelOnNpcParamChange()
    {
        var req = new EREnemyPlacementRequest();
        Assert.Equal(-1, req.TalkId);

        var msb = new MSBE();
        var built = EREnemyImporterService.BuildEnemyPart(msb, "m01_00_00_00", req, out _);
        Assert.Equal(-1, built.TalkID);
        Assert.Equal(-1, built.PartsDrawParamID);

        Assert.True(CharacterComposition.IsAppearanceProperty("NPCParamID"));
        Assert.True(CharacterComposition.IsAppearanceProperty("NpcParamId"));
        Assert.True(CharacterComposition.IsAppearanceProperty("CharaInitID"));
        Assert.True(CharacterComposition.IsAppearanceProperty("CharaInitParamId"));
        Assert.False(CharacterComposition.IsAppearanceProperty("Position"));
    }
}
