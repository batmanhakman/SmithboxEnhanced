using Andre.IO.VFS;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone5SharedTextureTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("SmithboxM5Textures_").FullName;
    private readonly string source;
    private readonly string output;
    private readonly ProjectEntry project;

    public ERMilestone5SharedTextureTests()
    {
        source = Directory.CreateDirectory(Path.Combine(root, "source", "chr")).FullName;
        output = Directory.CreateDirectory(Path.Combine(root, "mod")).FullName;
        project = new ProjectEntry { Descriptor = new ProjectDescriptor { ProjectType = ProjectType.ER, ProjectPath = output } };
        project.Locator = new ProjectFileLocator(project);
        project.VFS = new ProjectVFS(project) { ProjectFS = new RealVirtualFileSystem(output, false) };
    }

    public void Dispose()
    {
        project.VFS.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private void WriteTextures(string archive, params (string Name, byte Marker)[] entries)
    {
        var tpf = new TPF();
        foreach (var (name, marker) in entries)
        {
            var dds = new DDS
            {
                dwFlags = DDS.DDSD.CAPS | DDS.DDSD.HEIGHT | DDS.DDSD.WIDTH | DDS.DDSD.PIXELFORMAT,
                dwHeight = 4, dwWidth = 4, dwPitchOrLinearSize = 8, dwMipMapCount = 1,
                ddspf = new DDS.PIXELFORMAT { dwFlags = DDS.DDPF.FOURCC, dwFourCC = "DXT1" },
                dwCaps = DDS.DDSCAPS.TEXTURE
            };
            tpf.Textures.Add(new TPF.Texture(TPF.TPFPlatform.PC)
            {
                Name = name, Bytes = dds.Write(Enumerable.Repeat(marker, 8).ToArray())
            });
        }
        using var bnd = new BND4();
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 100, @"chr\shared.tpf", tpf.Write()));
        File.WriteAllBytes(Path.Combine(source, archive), bnd.Write(ERWorldCreatorConstants.ErDcxType));
    }

    private ERCharacterPortResult Export(string id = "c5010", bool overwrite = false, Action<Action> publish = null)
    {
        var model = ERCustomShapeBuilder.BuildFlver2("Master", new ERCustomShapeSpec());
        model.Header.Version = 0x20014;
        model.Skeletons = null;
        model.GXLists.Clear();
        model.Materials[0] = new FLVER2.Material("Body", @"chr\C[AMSN].mtd", 0)
        {
            Textures =
            [
                new FLVER2.Texture { ParamName = "g_DiffuseTexture", Path = @"tex\c5019_a.tga" },
                new FLVER2.Texture { ParamName = "g_BumpmapTexture", Path = @"tex\C5019_n.tga" }
            ]
        };
        using var bnd = new BND4();
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 200, $@"chr\{id}.flver", model.Write()));
        File.WriteAllBytes(Path.Combine(source, $"{id}.chrbnd.dcx"), bnd.Write(ERWorldCreatorConstants.ErDcxType));
        return ERCrossGameCharacterPortService.PortEnemyToEldenRing(project, new ERCharacterPortRequest
        {
            SourceDirectory = Path.Combine(root, "source"), SourceChrId = id, TargetChrId = "c8500",
            AllowOverwriteExistingId = overwrite,
            UpgradeHavokSkeletonAndAnims = false, RemapTae = false, ScaffoldParams = false, AttachAiScript = false
        }, publish: publish);
    }

    private Dictionary<string, byte> ReadLod(string lod)
    {
        using var bnd = BND4.Read(File.ReadAllBytes(Path.Combine(output, "chr", $"c8500_{lod}.texbnd.dcx")));
        Assert.Equal(ERWorldCreatorConstants.ErDcxType, bnd.Compression);
        return TPF.Read(Assert.Single(bnd.Files).Bytes).Textures
            .ToDictionary(t => t.Name, t => t.Bytes[^1], StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void SharedBinder_NoLocalTextures_ReopensBothLodsWithOnlyReferencedNames()
    {
        WriteTextures("c5019.texbnd.dcx", ("c5019_a", 21), ("c5019_n", 22), ("c5019_other_a", 40));
        var result = Export();
        Assert.True(result.Success, result.Error);
        Assert.Equal("/chr/c8500_h.texbnd.dcx", result.TexBndVfsPath);
        Assert.Contains(result.Notes, n => n.Contains("c5019") && n.Contains("c5010"));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("Missing texture") || w.Contains("No TPFs"));
        using var chr = BND4.Read(File.ReadAllBytes(Path.Combine(output, "chr", "c8500.chrbnd.dcx")));
        var flver = FLVER2.Read(chr.Files.Single(f => f.ID == 200).Bytes);
        var names = Assert.Single(flver.Materials).Textures.Select(t => Path.GetFileNameWithoutExtension(t.Path)).ToArray();
        Assert.Equal(2, names.Length);
        foreach (var lod in new[] { "h", "l" })
        {
            var textures = ReadLod(lod);
            Assert.Equal(2, textures.Count);
            foreach (var name in names)
                Assert.Equal(name.EndsWith("_a") ? 21 : 22, textures[lod == "h" ? name : name + "_l"]);
        }
    }

    [Fact]
    public void SharedBinder_PreservesLocalOverrideAndDistinctSharedLods()
    {
        WriteTextures("c5010.texbnd.dcx", ("c5019_a", 81));
        WriteTextures("c5019_h.texbnd.dcx", ("c5019_a", 41), ("c5019_n", 42));
        WriteTextures("c5019_l.texbnd.dcx", ("c5019_n_l", 12));
        var result = Export();
        Assert.True(result.Success, result.Error);
        var high = ReadLod("h");
        var low = ReadLod("l");
        Assert.Equal(81, high["c5019_a"]);
        Assert.Equal(81, low["c5019_a_l"]);
        Assert.Equal(42, high["c5019_n"]);
        Assert.Equal(12, low["c5019_n_l"]);
    }

    [Fact]
    public void Variant_ResolvesMissingReferencesFromBaseEmbeddedTpf()
    {
        WriteTextures("c5010.chrbnd.dcx", ("c5019_a", 11), ("c5019_n", 12));
        var result = Export("c5011");
        Assert.True(result.Success, result.Error);
        Assert.Equal(11, ReadLod("h")["c5019_a"]);
        Assert.Equal(12, ReadLod("l")["c5019_n_l"]);
    }

    [Fact]
    public void CorruptSharedBinder_NamesSourceAndPublishesNothing()
    {
        File.WriteAllBytes(Path.Combine(source, "c5019.texbnd.dcx"), [1, 2, 3]);
        var result = Export();
        Assert.False(result.Success);
        Assert.Contains("/chr/c5019.texbnd.dcx", result.Error);
        Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void MissingPair_RequiresExplicitOverwriteAndRecordsBothFilesForRepeatImports()
    {
        var first = Export();
        Assert.True(first.Success, first.Error);
        Assert.Empty(first.TexBndVfsPath);
        var metadata = Path.Combine(output, ".smithbox", "er_ports", "c8500.json");
        var original = File.ReadAllBytes(metadata);
        WriteTextures("c5019.texbnd.dcx", ("c5019_a", 21), ("c5019_n", 22));
        Assert.False(Export().Success);
        Assert.Equal(original, File.ReadAllBytes(metadata));
        Assert.Empty(Directory.GetFiles(Path.Combine(output, "chr"), "*.texbnd.dcx"));

        var repair = Export(overwrite: true);
        Assert.True(repair.Success, repair.Error);
        Assert.Equal(21, ReadLod("h")["c5019_a"]);
        Assert.Equal(22, ReadLod("l")["c5019_n_l"]);
        var manifest = File.ReadAllText(metadata);
        Assert.Contains("/chr/c8500_h.texbnd.dcx", manifest);
        Assert.Contains("/chr/c8500_l.texbnd.dcx", manifest);
        WriteTextures("c5019.texbnd.dcx", ("c5019_a", 41), ("c5019_n", 42));
        var repeated = Export(overwrite: true);
        Assert.True(repeated.Success, repeated.Error);
        Assert.Equal(41, ReadLod("h")["c5019_a"]);

        File.Delete(Path.Combine(source, "c5019.texbnd.dcx"));
        var regression = Export(overwrite: true);
        Assert.False(regression.Success);
        Assert.Contains("change the set of character files", regression.Error);
        Assert.Equal(42, ReadLod("l")["c5019_n_l"]);
        Assert.Equal(manifest, File.ReadAllText(metadata));
    }

    [Theory]
    [InlineData("h", false)]
    [InlineData("l", true)]
    public void MissingPair_RefusesUnownedFilesEvenIfCreatedWhileImportRuns(string lod, bool duringImport)
    {
        var first = Export();
        Assert.True(first.Success, first.Error);
        var originals = Directory.GetFiles(output, "*", SearchOption.AllDirectories)
            .ToDictionary(file => file, File.ReadAllBytes);
        WriteTextures("c5019.texbnd.dcx", ("c5019_a", 21), ("c5019_n", 22));
        string occupied = Path.Combine(output, "chr", $"c8500_{lod}.texbnd.dcx");
        if (duringImport)
        {
            Action finish = null;
            var pending = Export(overwrite: true, publish: action => finish = action);
            Assert.True(finish != null, pending.Error);
            File.WriteAllText(occupied, "independent edit");
            var failure = Assert.Throws<IOException>(() => finish());
            Assert.Contains(Path.GetFileName(occupied), failure.Message);
        }
        else
        {
            File.WriteAllText(occupied, "independent edit");
            var failed = Export(overwrite: true);
            Assert.False(failed.Success);
            Assert.Contains(Path.GetFileName(occupied), failed.Error);
        }
        Assert.Equal("independent edit", File.ReadAllText(occupied));
        Assert.Single(Directory.GetFiles(Path.Combine(output, "chr"), "*.texbnd.dcx"));
        foreach (var (file, bytes) in originals)
            Assert.Equal(bytes, File.ReadAllBytes(file));
    }
}
