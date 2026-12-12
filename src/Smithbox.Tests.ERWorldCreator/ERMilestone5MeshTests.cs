using Havok;
using Havok.Files;
using Havok.Shared;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using StudioCore.Editors.MaterialEditor;
using System.Numerics;
using Xunit;
using Converter = StudioCore.Editors.MapEditor.ERWorldCreator.ERCrossGameFlverMaterialConverter;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone5MeshTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("SmithboxM5Mesh_").FullName;
    private readonly ProjectEntry _project;

    public ERMilestone5MeshTests()
    {
        _project = new ProjectEntry
        {
            Descriptor = new ProjectDescriptor
            {
                ProjectType = ProjectType.ER,
                ProjectPath = Directory.CreateDirectory(Path.Combine(_root, "mod")).FullName
            }
        };
        _project.Locator = new ProjectFileLocator(_project);
        _project.VFS = new ProjectVFS(_project);
        _project.VFS.Initialize();
    }

    public void Dispose()
    {
        _project.VFS.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static FLVER2 Model()
    {
        var model = new FLVER2();
        model.Header.Version = 0x20014;
        model.Nodes.Add(new FLVER.Node { Name = "root", Translation = new(5, 0, 0) });
        model.Nodes.Add(new FLVER.Node { Name = "post", ParentIndex = 0, Translation = new(0, 2, 0), Scale = new(3, 1, 1) });
        model.Materials.Add(new FLVER2.Material("stone", @"map\stone.mtd", 0)
        {
            Textures = [new FLVER2.Texture { ParamName = "g_DiffuseTexture", Path = @"map\stone_a.dds" }]
        });
        model.BufferLayouts.Add(new FLVER2.BufferLayout
        {
            new(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal),
            new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.BoneIndices),
            new(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.BoneWeights),
            new(FLVER.LayoutType.Short2, FLVER.LayoutSemantic.UV)
        });
        var mesh = new FLVER2.Mesh
        {
            NodeIndex = 1, BoneIndices = [1],
            VertexBuffers = [new FLVER2.VertexBuffer(0)],
            FaceSets = [new FLVER2.FaceSet { Indices = [0, 1, 2] }]
        };
        foreach (var p in new[] { Vector3.Zero, Vector3.UnitZ, Vector3.UnitX })
            mesh.Vertices.Add(new FLVER.Vertex(1, 0, 0) { Position = p, Normal = Vector3.UnitY, UVs = [p] });
        model.Meshes.Add(mesh);
        return model;
    }

    private static TPF Texture(string name, byte marker)
    {
        var dds = new DDS
        {
            dwFlags = DDS.DDSD.CAPS | DDS.DDSD.HEIGHT | DDS.DDSD.WIDTH | DDS.DDSD.PIXELFORMAT,
            dwHeight = 4, dwWidth = 4, dwPitchOrLinearSize = 8, dwMipMapCount = 1,
            ddspf = new DDS.PIXELFORMAT { dwFlags = DDS.DDPF.FOURCC, dwFourCC = "DXT1" },
            dwCaps = DDS.DDSCAPS.TEXTURE
        };
        var bytes = dds.Write(Enumerable.Repeat(marker, 8).ToArray());
        return new TPF { Textures = [new TPF.Texture(TPF.TPFPlatform.PC) { Name = name, Format = 0, Bytes = bytes }] };
    }

    private static byte[] Prop(FLVER2 model, byte[] tpf = null)
    {
        using var binder = new BND4();
        binder.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, @"obj\o100100.flver", model.Write()));
        binder.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, @"obj\o100100.tpf", tpf ?? Texture("stone_a", 42).Write()));
        return binder.Write(DCX.Type.DCX_DFLT_10000_44_9);
    }

    [Fact]
    public void RigidMesh_WithSkinningBuffer_UsesNormalWAndParentTransformExactlyOnce()
    {
        var model = Model();
        Converter.ConvertFlverToEldenRing(model, ERPortSourceGame.DS3, true, out _);
        var converted = FLVER2.Read(model.Write());
        var mesh = Assert.Single(converted.Meshes);
        Assert.False(mesh.UseBoneWeights);
        Assert.Empty(mesh.BoneIndices);
        Assert.All(mesh.Vertices, v => Assert.Equal(1, v.NormalW));
        Assert.Equal(Vector3.UnitX, mesh.Vertices[2].Position);
        Assert.Equal(new Vector3(5, 2, 0), converted.Header.BoundingBoxMin);
        Assert.Equal(new Vector3(8, 2, 1), converted.Header.BoundingBoxMax);
        Assert.Equal(new Vector3(6.5f, 2f, 0.5f), mesh.BoundingBox.Unk);
        Assert.Equal(1, converted.Skeletons.BaseSkeleton[0].FirstChildIndex);
        Assert.Equal(0, converted.Skeletons.AllSkeletons[1].ParentIndex);
    }

    [Theory]
    [InlineData(255, FLVER.LayoutType.UByte4)]
    [InlineData(256, FLVER.LayoutType.UShort4)]
    public void Skinning_LocalAndGlobalBuffers_PreserveReferencesAndFiniteWeights(int target, FLVER.LayoutType expected)
    {
        var model = Model();
        while (model.Nodes.Count <= target)
            model.Nodes.Add(new FLVER.Node { ParentIndex = 0, Name = $"bone{model.Nodes.Count}" });
        var local = model.Meshes[0];
        var global = Model().Meshes[0];
        model.Meshes.Add(global);
        local.UseBoneWeights = global.UseBoneWeights = true;
        local.BoneIndices = [target, 1];
        global.BoneIndices.Clear();
        foreach (var mesh in model.Meshes)
        foreach (var vertex in mesh.Vertices)
        {
            vertex.BoneIndices[0] = mesh == local ? 0 : 1;
            vertex.BoneIndices[1] = mesh == local ? 1 : 0;
            vertex.BoneWeights[0] = 0.5f;
            vertex.BoneWeights[1] = 0.25f;
            vertex.BoneWeights[2] = target == 255 ? float.PositiveInfinity : -1f;
            vertex.BoneWeights[3] = float.NaN;
        }
        Converter.ConvertFlverToEldenRing(model, ERPortSourceGame.DS3, true, out _);
        var converted = FLVER2.Read(model.Write());
        foreach (var mesh in converted.Meshes)
        {
            bool wide = mesh == converted.Meshes[0];
            var layout = converted.BufferLayouts[mesh.VertexBuffers.Single().LayoutIndex];
            Assert.Equal(wide ? expected : FLVER.LayoutType.UByte4, layout.Single(m => m.Semantic == FLVER.LayoutSemantic.BoneIndices).Type);
            Assert.Empty(mesh.BoneIndices);
            Assert.All(mesh.Vertices, vertex =>
            {
                Assert.Equal(wide ? target : 1, vertex.BoneIndices[0]);
                Assert.Equal(wide ? 1 : 0, vertex.BoneIndices[1]);
                Assert.InRange(vertex.BoneWeights[0], 0.665f, 0.668f);
                Assert.InRange(vertex.BoneWeights[1], 0.332f, 0.335f);
                Assert.Equal(0, vertex.BoneWeights[2]);
                Assert.Equal(0, vertex.BoneWeights[3]);
            });
        }
        Assert.Equal(Vector3.Zero, converted.Header.BoundingBoxMin);
        Assert.Equal(new Vector3(1, 0, 1), converted.Header.BoundingBoxMax);
    }

    [Fact]
    public void InvalidHierarchyAndNonFiniteGeometry_RejectBeforeExport()
    {
        var model = Model();
        model.Nodes[0].ParentIndex = 1;
        Assert.Throws<InvalidDataException>(() => Converter.ConvertFlverToEldenRing(model, ERPortSourceGame.DS3, true, out _));
        model = Model();
        model.Meshes[0].Vertices[0].Position = new(float.NaN);
        Assert.Throws<InvalidDataException>(() => Converter.ConvertFlverToEldenRing(model, ERPortSourceGame.DS3, false, out _));
    }

    [Fact]
    public void MaterialBank_UsesTargetSamplerAndFillsOmittedSourceSampler()
    {
        var model = Model();
        var entry = new FileDictionaryEntry { Path = "/material/allmaterial.matbinbnd.dcx" };
        var wrapper = new MATBINWrapper(_project, entry, _project.VFS.ProjectFS);
        wrapper.InsertFile(0, new MATBINFileWrapper("m10_00_067.matbin", new MATBIN
        {
            Samplers = [new() { Type = "ER_AlbedoMap_0" }, new() { Type = "ER_NormalMap_0" }]
        }));
        using var bank = new MaterialBank("ER", _project, _project.VFS.ProjectFS);
        bank.MATBINs[entry] = wrapper;
        bank.RebuildLookups();
        var source = new MATBIN
        {
            Samplers = [new() { Type = "g_BumpmapTexture", Path = @"old\stone_n.tga", Unk14 = new(2, 2) }]
        };
        Converter.RemapMaterialsToEldenRing(model, ERPortSourceGame.DS3, false, bank, sourceMatbinLookup: key => key == "stone" ? source : null);
        var mapped = FLVER2.Read(model.Write()).Materials.Single();
        Assert.Equal(Converter.ErMapMatbinStone, mapped.MTD);
        Assert.EndsWith("stone_a.tif", mapped.Textures.Single(t => t.ParamName == "ER_AlbedoMap_0").Path);
        var normal = Assert.Single(mapped.Textures, t => t.ParamName == "ER_NormalMap_0");
        Assert.EndsWith("stone_n.tif", normal.Path);
        Assert.Equal(new Vector2(2), normal.TilingScale);
    }

    [Theory]
    [InlineData("h", "skin_a", 91)]
    [InlineData("l", "skin_a_l", 43)]
    public void TextureLod_PrefersRequestedPayloadOverFallbackRegardlessOfInputOrder(string lod, string name, int marker)
    {
        var hi = Texture("skin_a", 91);
        var lo = Texture("skin_a_l", 43);
        var bytes = Converter.PackErChrTexBnd("c8599", [("one.tpf", lod == "h" ? lo : hi), ("two.tpf", lod == "h" ? hi : lo)], lod);
        using var bnd = BND4.Read(bytes);
        var entry = Assert.Single(bnd.Files);
        Assert.EndsWith($"c8599_{lod}.tpf", entry.Name);
        var tex = Assert.Single(TPF.Read(entry.Bytes).Textures);
        Assert.Equal(name, tex.Name);
        Assert.Equal(marker, tex.Bytes[^1]);
        Assert.Equal("skin_a", hi.Textures[0].Name);
        Assert.Equal("skin_a_l", lo.Textures[0].Name);
    }

    [Fact]
    public void StaticPort_ReopensGeometryBothCollisionsCatalogAndPlacement()
    {
        var source = Prop(Model());
        var srcDir = Directory.CreateDirectory(Path.Combine(_root, "DS3", "obj")).FullName;
        var path = Path.Combine(srcDir, "o100100.objbnd.dcx");
        File.WriteAllBytes(path, source);
        var scan = ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.DS3, Path.Combine(_root, "DS3"));
        var candidate = Assert.Single(scan.Candidates, c => c.Kind == ERPortAssetKind.PropOrAsset);
        using var mount = ERCrossGameSourceMount.Open(candidate.SourceGame, scan.SourceDirectory);
        var result = Converter.PortStaticAssetAsErAeg(_project, candidate.SourceGame,
            mount.ReadFileBytes(candidate.PrimaryVfsPath), "AEG950_001", mount: mount);
        Assert.True(result.Success, result.Error);
        Assert.Equal(1, result.CollisionTriangleCount);
        Assert.Equal(1, result.RepackedTextureCount);
        Assert.Equal(source, File.ReadAllBytes(path));
        using var reloaded = new ProjectVFS(_project);
        reloaded.Initialize();
        byte[] Read(string vfs) => reloaded.ProjectFS.ReadFileOrThrow(vfs).ToArray();
        using var bnd = BND4.Read(Read(result.GeomBndVfsPath));
        Assert.Equal(DCX.Type.DCX_DFLT_10000_44_9, bnd.Compression);
        var model = FLVER2.Read(bnd.Files.Single(f => f.ID == 200).Bytes);
        Assert.Equal(0x2001A, model.Header.Version);
        Assert.Equal(2, model.Header.Unk5D);
        Assert.Equal(new Vector3(5, 2, 0), model.Header.BoundingBoxMin);
        Assert.Equal(new Vector3(8, 2, 1), model.Header.BoundingBoxMax);
        Assert.Equal(new Vector3(1.5f, 0.05f, 0.5f), model.Meshes[0].BoundingBox.Min);
        Assert.Equal(Vector3.Zero, model.Meshes[0].BoundingBox.Max);
        Assert.Equal(new Vector3(6.5f, 2, 0.5f), model.Meshes[0].BoundingBox.Unk);
        var sampler = Assert.Single(model.Materials.Single().Textures);
        Assert.Equal("M_AMSN__snp_Texture2D_0_AlbedoMap_0", sampler.ParamName);
        Assert.DoesNotContain(@"\chr\", sampler.Path);
        Assert.StartsWith(@"N:\GR\data\Asset\Environment\texture\AET950\AET950_001_", sampler.Path);
        var tpf = TPF.Read(Read("/asset/aet/aet950/aet950_001.tpf.dcx"));
        Assert.Equal(DCX.Type.DCX_DFLT_10000_44_9, tpf.Compression);
        var texture = Assert.Single(tpf.Textures);
        Assert.Equal(Path.GetFileNameWithoutExtension(sampler.Path), texture.Name);
        Assert.Equal(42, texture.Bytes[^1]);
        foreach (var suffix in new[] { "h", "l" })
        {
            using var collision = BND4.Read(Read($"/asset/aeg/aeg950/aeg950_001_{suffix}.geomhkxbnd.dcx"));
            Assert.Equal(DCX.Type.DCX_DFLT_10000_44_9, collision.Compression);
            var hkx = Assert.Single(collision.Files);
            Assert.EndsWith($"AEG950_001_{suffix.ToUpperInvariant()}.hkx", hkx.Name);
            var doc = HavokFile.Read(hkx.Bytes.ToArray(), HavokProfile.ER);
            var report = ERHavokCollisionValidator.ValidateDocument(doc, suffix, 1);
            Assert.True(report.IsValid, string.Join(", ", report.Errors));
            Assert.Contains(ERWorldCreatorConstants.CollisionSurfacePresets[0].HitMaterialId, report.HitMaterialIds);
            var tri = Assert.Single(CollisionGeometry.Submeshes(doc.Objects));
            Assert.Equal(3, tri.Count);
            Assert.InRange(tri.Max(v => v.X), 7.99f, 8.01f);
            Assert.All(tri, v => Assert.InRange(v.Y, 1.99f, 2.01f));
        }
        var catalog = new ERAssetCatalog();
        catalog.IndexSynchronously(_project.Locator.AssetFiles.Entries, _project.Locator.HavokAssetFiles.Entries, [], []);
        var entry = Assert.Single(catalog.Query(ERAssetCategory.AegAsset, "950_001", true, false));
        Assert.Equal("AEG950_001", entry.Id);
        var msb = ERMapScaffolder.BuildMinimalMsbe("m31_08_00_00", Vector3.UnitY, false, Vector3.Zero, out _);
        ERAssetPlacementService.AddAegAssetToMsbe(msb, entry.Id, new(2, 0, 3));
        var placed = MSBE.Read(msb.Write());
        var asset = Assert.Single(placed.Parts.Assets, a => a.ModelName == entry.Id);
        Assert.Equal(new Vector3(2, 0, 3), asset.Position);
        Assert.Equal(-1, asset.DisplayGroupStruct.Condition);
        Assert.All(asset.DisplayDataStruct.AltDrawGroupsMask, g => Assert.Equal(uint.MaxValue, g));
        Assert.Single(placed.Models.Assets, m => m.Name == asset.ModelName);
    }

    [Fact]
    public async Task StaticPort_SekiroMtdAndExternalMapTpf_PublishOnlyWhenRequested()
    {
        var source = Path.Combine(_root, "Sekiro");
        Directory.CreateDirectory(Path.Combine(source, "mtd"));
        var area = Directory.CreateDirectory(Path.Combine(source, "map", "m30")).FullName;
        var model = Model();
        model.Materials[0].Textures.Clear();
        var mtd = new MTD
        {
            Textures = [new() { Extended = true, Type = "g_DiffuseTexture", Path = @"map\m30\m30_stone_a.tga" }]
        };
        using var material = new BND4();
        material.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 3, @"map\stone.mtd", mtd.Write()));
        File.WriteAllBytes(Path.Combine(source, "mtd", "allmaterialbnd.mtdbnd.dcx"), material.Write(ERWorldCreatorConstants.ErDcxType));
        using var archive = new BXF4();
        archive.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1, "m30_stone_a.tpf", Texture("m30_stone_a", 30).Write()));
        archive.Write(Path.Combine(area, "m30_0000.tpfbhd"), Path.Combine(area, "m30_0000.tpfbdt"));
        using var binder = new BND4();
        binder.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 2, @"map\m30_00_00_00_030000.flver", model.Write()));

        Action publish = null;
        using var mount = ERCrossGameSourceMount.Open(ERPortSourceGame.Sekiro, source);
        var result = Converter.PortStaticAssetAsErAeg(_project, mount.SourceGame, binder.Write(), "aeg950_101",
            bakeCollision: false, mount: mount, publish: finish => publish = finish);
        Assert.False(result.Success);
        Assert.Empty(Directory.EnumerateFiles(_project.Descriptor.ProjectPath, "*", SearchOption.AllDirectories));
        Assert.True(publish != null, result.Error);
        var catalog = new ERAssetCatalog();
        catalog.StartBackgroundIndex(_project);
        publish();
        Assert.True(result.Success, result.Error);
        Assert.Equal(1, result.RepackedTextureCount);
        Assert.Empty(_project.Locator.HavokAssetFiles.Entries);
        var tpf = TPF.Read(_project.VFS.ProjectFS.ReadFileOrThrow(result.TextureVfsPath));
        Assert.Equal(30, Assert.Single(tpf.Textures).Bytes[^1]);
        catalog.StartBackgroundIndex(_project, refreshPending: true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (catalog.IsIndexing)
            await Task.Delay(10, timeout.Token);
        var entry = Assert.Single(catalog.Entries);
        Assert.Equal("AEG950_101", entry.Id);
        Assert.False(entry.HasBuiltInCollision);
    }

    [Fact]
    public void StaticPort_NightreignMatbinAndAet_RejectsMissingTextureThenReopensResolvedPaths()
    {
        var source = Path.Combine(_root, "NR");
        Directory.CreateDirectory(Path.Combine(source, "material"));
        var model = Model();
        model.Materials[0].MTD = "stone.matxml";
        model.Materials[0].Textures.Clear();
        var matbin = new MATBIN { Samplers = [new() { Type = "NR_AlbedoMap", Path = "AET210_023_a.tif" }] };
        using var material = new BND4();
        material.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 12, "stone.matbin", matbin.Write()));
        File.WriteAllBytes(Path.Combine(source, "material", "allmaterial.matbinbnd.dcx"), material.Write(ERWorldCreatorConstants.ErDcxType));
        using var mount = ERCrossGameSourceMount.Open(ERPortSourceGame.Nightreign, source);
        var input = Prop(model);
        var missing = Converter.PortStaticAssetAsErAeg(_project, mount.SourceGame, input, "aeg950_102", mount: mount);
        Assert.False(missing.Success);
        Assert.Contains("AET210_023_a", missing.Error);
        Assert.Empty(_project.Locator.AssetFiles.Entries);
        var group = Directory.CreateDirectory(Path.Combine(source, "asset", "aet", "aet210")).FullName;
        File.WriteAllBytes(Path.Combine(group, "aet210_023.tpf.dcx"), Texture("AET210_023_a", 79).Write(ERWorldCreatorConstants.ErDcxType));
        var resolved = Converter.PortStaticAssetAsErAeg(_project, mount.SourceGame, input, "aeg950_102", mount: mount);
        Assert.True(resolved.Success, resolved.Error);
        var texture = Assert.Single(TPF.Read(_project.VFS.ProjectFS.ReadFileOrThrow(resolved.TextureVfsPath)).Textures);
        Assert.Equal(79, texture.Bytes[^1]);
        using var geom = BND4.Read(_project.VFS.ProjectFS.ReadFileOrThrow(resolved.GeomBndVfsPath));
        var sampler = Assert.Single(FLVER2.Read(geom.Files.Single(f => f.ID == 200).Bytes).Materials[0].Textures);
        Assert.Equal(texture.Name + ".tif", Path.GetFileName(sampler.Path));
        Assert.Equal("NR_AlbedoMap", sampler.ParamName);
    }

    [Fact]
    public void StaticPort_CancelBeforePublicationLeavesNoFilesOrCatalogEntries()
    {
        Action publish = null;
        using var cancellation = new CancellationTokenSource();
        var result = Converter.PortStaticAssetAsErAeg(_project, ERPortSourceGame.DS3, Prop(Model()), "aeg950_103",
            publish: finish => publish = finish, token: cancellation.Token);
        Assert.True(publish != null, result.Error);
        cancellation.Cancel();
        publish();
        Assert.False(result.Success);
        Assert.NotEmpty(result.Error);
        Assert.Empty(Directory.GetFiles(_project.Descriptor.ProjectPath, "*", SearchOption.AllDirectories));
        Assert.Empty(_project.Locator.AssetFiles.Entries);
    }

    [Fact]
    public void StaticPort_RepeatAndConflictingLowLodLeaveExistingFilesIntact()
    {
        var bytes = Prop(Model());
        var first = Converter.PortStaticAssetAsErAeg(_project, ERPortSourceGame.DS3, bytes, "aeg950_001");
        Assert.True(first.Success, first.Error);
        var files = Directory.GetFiles(_project.Descriptor.ProjectPath, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var changed = Model();
        changed.Nodes[1].Translation += Vector3.UnitY;
        var repeat = Converter.PortStaticAssetAsErAeg(_project, ERPortSourceGame.DS3, Prop(changed), "AEG950_001");
        Assert.False(repeat.Success);
        Assert.Contains("aeg950_001", repeat.Error, StringComparison.OrdinalIgnoreCase);
        foreach (var (path, payload) in files)
            Assert.Equal(payload, File.ReadAllBytes(path));
        _project.VFS.ProjectFS.WriteFile("asset/aeg/aeg950/aeg950_002_l.geomhkxbnd.dcx", new byte[] { 94 });
        var conflict = Converter.PortStaticAssetAsErAeg(_project, ERPortSourceGame.DS3, bytes, "aeg950_002");
        Assert.False(conflict.Success);
        Assert.False(_project.VFS.ProjectFS.FileExists("/asset/aeg/aeg950/aeg950_002.geombnd.dcx"));
        Assert.Equal(new byte[] { 94 }, _project.VFS.ProjectFS.ReadFileOrThrow("/asset/aeg/aeg950/aeg950_002_l.geomhkxbnd.dcx").ToArray());
        Assert.Single(_project.Locator.AssetFiles.Entries);
        Assert.Equal(2, _project.Locator.HavokAssetFiles.Entries.Count);
    }

    [Theory]
    [InlineData("invalid index", "aeg950_006")]
    [InlineData("missing pixels", "aeg950_007")]
    [InlineData("empty collision", "aeg950_003")]
    [InlineData("broken texture", "aeg950_004")]
    [InlineData("invalid ID", "aeg950_005_extra")]
    public void StaticPort_InvalidDataLeavesNoOutput(string problem, string id)
    {
        var model = Model();
        if (problem == "empty collision")
            model.Meshes[0].FaceSets[0].Indices = [0, 0, 0];
        if (problem == "invalid index")
            model.Meshes[0].FaceSets[0].Indices = [0, 1, 3];
        var texture = Texture("stone_a", 42);
        if (problem == "missing pixels")
            texture.Textures[0].Bytes = texture.Textures[0].Bytes[..128];
        var source = Prop(model, problem == "broken texture" ? new byte[] { 1, 2, 3 } : texture.Write());
        var result = Converter.PortStaticAssetAsErAeg(_project, ERPortSourceGame.DS3, source, id, bakeCollision: problem != "invalid index");
        Assert.False(result.Success);
        Assert.Contains(problem switch
        {
            "empty collision" => "triangle",
            "broken texture" or "missing pixels" => "o100100.tpf",
            "invalid index" => "triangle indices",
            _ => "AEG ID"
        }, result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(_project.Descriptor.ProjectPath, "*", SearchOption.AllDirectories));
        Assert.Empty(_project.Locator.AssetFiles.Entries);
        Assert.Empty(_project.Locator.HavokAssetFiles.Entries);
    }
}
