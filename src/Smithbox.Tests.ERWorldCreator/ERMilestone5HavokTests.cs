using Andre.IO.VFS;
using Havok;
using Havok.Files;
using Havok.Formats.Packfile;
using Havok.Formats.Tagfile;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using StudioCore.Renderer;
using System.Numerics;
using Xunit;
using DS = Havok.hk2014;
using ER = Havok.hk2018;
using Port = StudioCore.Editors.MapEditor.ERWorldCreator.ERCrossGameCharacterPortService;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone5HavokTests
{
    private static DS.hkaAnimationContainer Clip()
    {
        var animation = new DS.hkaInterleavedUncompressedAnimation
        {
            m_type = DS.hkaAnimation.AnimationType.HK_INTERLEAVED_ANIMATION,
            m_duration = 1f,
            m_numberOfTransformTracks = 1,
            m_transforms =
            [
                new() { m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new() { m_rotation = Quaternion.Identity, m_scale = Vector4.One, m_translation = Vector4.UnitY }
            ],
            m_extractedMotion = new DS.hkaDefaultAnimatedReferenceFrame
            {
                m_forward = Vector4.UnitZ,
                m_up = Vector4.UnitY,
                m_duration = 1f,
                m_referenceFrameSamples = [Vector4.Zero, new(0, 0, 3, 0.25f)]
            }
        };
        return new DS.hkaAnimationContainer
        {
            m_animations = [animation],
            m_bindings = [new() { m_animation = animation, m_originalSkeletonName = "c4354", m_transformTrackToBoneIndices = [0] }]
        };
    }

    private static byte[] Pack(DS.hkaAnimationContainer container)
    {
        var root = new DS.hkRootLevelContainer
        {
            m_namedVariants = [new() { m_name = "Merged Animation Container", m_className = "hkaAnimationContainer", m_variant = container }]
        };
        return new HavokPackfileSerializer(HavokFile.ClassSetFor(HavokProfile.DS3)).Write(root);
    }

    internal static byte[] Ds3Clip(short bone = 0)
    {
        var source = Clip();
        source.m_bindings.Single().m_transformTrackToBoneIndices = [bone];
        return Pack(source);
    }

    private static byte[] ErCompendium(params byte[][] sourceFiles)
    {
        var er = HavokFile.ClassSetFor(HavokProfile.ER);
        var serializer = new HavokTagfileSerializer(er, TagfileDialect.Hk2018);
        var types = sourceFiles.SelectMany(file =>
                HavokTagfileSerializer.ReadTypeDescriptions(Port.UpgradeHavokToEr2018(file, ERPortSourceGame.DS3)).Skip(1))
            .Select(t => er.Registry.GetType(t.Identity)).Distinct().ToList();
        return serializer.WriteCompendium(new HavokCompendium([0xABCUL], types, HavokSdk.Hk2018));
    }

    [Theory]
    [InlineData("relative")]
    [InlineData("split")]
    [InlineData("conflict")]
    public void ReopenedAnimationPackageFindsClipsOrRejectsConflictingIds(string layout)
    {
        var root = Directory.CreateTempSubdirectory("M5Animations_");
        try
        {
            var source = root.CreateSubdirectory("src");
            var chr = source.CreateSubdirectory("chr");
            var project = new ProjectEntry
            {
                Descriptor = new ProjectDescriptor { ProjectType = ProjectType.ER, ProjectPath = root.CreateSubdirectory("mod").FullName }
            };
            using var vfs = new ProjectVFS(project);
            project.VFS = vfs;
            project.Locator = new ProjectFileLocator(project);
            vfs.Initialize();

            void Save(string name, params BinderFile[] entries)
            {
                using var binder = new BND4 { Files = [.. entries] };
                File.WriteAllBytes(Path.Combine(chr.FullName, name), binder.Write(DCX.Type.DCX_DFLT_10000_44_9));
            }

            var model = new FLVER2();
            model.Header.Version = 0x20014;
            model.Nodes.Add(new FLVER.Node { Name = "Master", Flags = FLVER.Node.NodeFlags.Bone });
            model.Materials.Add(new FLVER2.Material("Body", @"chr\C[AMSN].mtd", 0));
            model.BufferLayouts.Add(new FLVER2.BufferLayout
            {
                new(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position),
                new(FLVER.LayoutType.UByte4, FLVER.LayoutSemantic.Normal)
            });
            var mesh = new FLVER2.Mesh
            {
                NodeIndex = 0, VertexBuffers = [new FLVER2.VertexBuffer(0)],
                FaceSets = [new FLVER2.FaceSet { Indices = [0, 1, 2] }]
            };
            foreach (var p in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY })
                mesh.Vertices.Add(new FLVER.Vertex(0, 0, 0) { Position = p, Normal = Vector3.UnitZ });
            model.Meshes.Add(mesh);
            Save("c4354.chrbnd.dcx", new BinderFile(Binder.FileFlags.Flag1, 200, @"chr\c4354.flver", model.Write()));

            var rig = new DS.hkaSkeleton
            {
                m_name = "c4354", m_parentIndices = [-1], m_bones = [new() { m_name = "Master" }],
                m_referencePose = [new() { m_rotation = Quaternion.Identity, m_scale = Vector4.One }]
            };
            var skeleton = new BinderFile(Binder.FileFlags.Flag1, 4_000_000, @"hkx\skeleton.hkx", Pack(new() { m_skeletons = [rig] }));
            var clip = new BinderFile(Binder.FileFlags.Flag1, 20, @"hkx\a000_000020.hkx", Ds3Clip());
            if (layout == "split")
            {
                Save("c4354.anibnd.dcx", skeleton);
                Save("c4354_div00.anibnd.dcx", clip);
                Save("c4354_a000_00.anibnd.dcx", new BinderFile(Binder.FileFlags.Flag1, 1_000_003_000, @"hkx\a000_003000.hkx", Ds3Clip()));
                var vanilla = root.CreateSubdirectory("vanilla");
                var tcm = ErCompendium(skeleton.Bytes.ToArray(), clip.Bytes.ToArray());
                using var template = new BND4();
                template.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7_000_000, @"hkx_compendium\c4711.compendium", tcm));
                File.WriteAllBytes(Path.Combine(vanilla.CreateSubdirectory("chr").FullName, "c4711.anibnd.dcx"),
                    template.Write(DCX.Type.DCX_DFLT_10000_44_9));
                vfs.VanillaFS = new RealVirtualFileSystem(vanilla.FullName, true);
            }
            else
                Save("c4354.anibnd.dcx", clip, skeleton);
            if (layout == "conflict")
                Save("c4354_div00.anibnd.dcx", new BinderFile(Binder.FileFlags.Flag1, 1_000_000_020, @"hkx\a000_000020.hkx", Ds3Clip()));

            var result = Port.PortEnemyToEldenRing(project, new ERCharacterPortRequest
            {
                SourceDirectory = source.FullName, SourceChrId = "c4354", TargetChrId = "c8500",
                ScaffoldParams = false, AttachAiScript = false, RemapTae = false
            });
            if (layout == "conflict")
            {
                Assert.False(result.Success);
                Assert.Contains("1000000020", result.Error);
                Assert.Empty(Directory.GetFiles(project.Descriptor.ProjectPath, "*", SearchOption.AllDirectories));
                return;
            }

            Assert.True(result.Success, result.Error);
            vfs.Initialize();
            using var package = AnimationPackage.Load(vfs.ProjectFS, ProjectType.ER, AnimatedModelKind.Character, "c8500", result.ChrBndVfsPath);
            Assert.NotNull(package);
            Assert.Equal("c8500", package.Skeleton.Name);
            Assert.Equal(layout == "split" ? 3 : 2, package.Animations.Count);
            Assert.Equal(1_000_000_020, package.FindAnimation(20).Id);
            if (layout == "split")
            {
                using var binder = BND4.Read(vfs.ProjectFS.ReadFileOrThrow(result.AniBndVfsPath));
                Assert.Single(binder.Files, f => f.ID == 7_000_000);
                Assert.All(binder.Files.Where(f => f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)),
                    f => Assert.Equal(0xABCUL, HavokFile.Sniff(f.Bytes.Span).CompendiumRef));
            }
            foreach (var id in layout == "split" ? new[] { 0, 20, 3000 } : new[] { 0, 20 })
            {
                var decoded = package.GetClip(package.FindAnimation(id));
                Assert.NotNull(decoded);
                Assert.Equal(Vector3.UnitY, decoded.Sample(0, 1).Translation);
                Assert.Equal(3f, decoded.RootMotion.Sample(1).Translation.Z);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void BindingOnlyClipIsIndexedOnceAndPlayableAfterCompendiumRoundTrip()
    {
        var source = Clip();
        source.m_animations.Clear();
        var binding = source.m_bindings.Single();
        var anim = (DS.hkaInterleavedUncompressedAnimation)binding.m_animation;
        anim.m_numberOfFloatTracks = 1;
        anim.m_floats = [0f, 0.8f];
        binding.m_floatTrackToFloatSlotIndices = [0];
        binding.m_transformTrackToBoneIndices = [1];
        var packed = Pack(source);

        // Build an independent TCM0 from the ER registry, then use its serialized table order.
        var tcm = ErCompendium(packed);
        var compendium = HavokFile.ReadCompendium(tcm, HavokProfile.ER);
        var bytes = Port.TryUpgradeHavokAnimationToEr2018(packed, ERPortSourceGame.DS3, null, compendium, overrideSkeletonName: "c8500");
        Assert.Equal(0xABCUL, HavokFile.Sniff(bytes).CompendiumRef);
        var mismatch = new HavokCompendium([0xDEFUL], compendium.Types, HavokSdk.Hk2018);
        Assert.Throws<InvalidOperationException>(() => HavokFile.Read(bytes, HavokProfile.ER, mismatch));
        var error = Assert.Throws<InvalidDataException>(() =>
            Port.UpgradeHavokToEr2018(bytes, ERPortSourceGame.Nightreign, mismatch));
        Assert.Contains("compendium", error.Message, StringComparison.OrdinalIgnoreCase);
        var standalone = Port.UpgradeHavokToEr2018(bytes, ERPortSourceGame.Nightreign, compendium);
        Assert.False(HavokFile.Sniff(standalone).UsesCompendium);
        var copied = HavokFile.Read(standalone, HavokProfile.ER);
        Assert.Equal(new Vector4(0f, 0f, 3f, 0.25f), Assert.Single(copied.ObjectsOf<ER.hkaDefaultAnimatedReferenceFrame>()).m_referenceFrameSamples.Last());

        var doc = HavokFile.Read(bytes, HavokProfile.ER, compendium);
        var container = Assert.Single(doc.ObjectsOf<ER.hkaAnimationContainer>());
        var result = Assert.Single(container.m_bindings);
        Assert.Same(Assert.Single(container.m_animations), result.m_animation);
        Assert.Equal("c8500", result.m_originalSkeletonName);
        var rig = new HavokSkeletonData { Names = ["Master", "Pelvis"], FloatSlots = ["Weight"] };
        var clip = HavokAnimationReader.ReadClip(ProjectType.ER, bytes, compendium, rig);
        Assert.Equal(new[] { -1, 0 }, clip.BoneToTrack);
        Assert.Equal(2, clip.FrameCount);
        Assert.Equal(Vector3.UnitY, clip.Sample(0, 1).Translation);
        Assert.Equal(0.8f, clip.SampleSlot(rig, 0, 1));
        Assert.Equal(3f, clip.RootMotion.Sample(1f).Translation.Z);
        Assert.Equal(MathF.Sin(0.25f), clip.RootMotion.Sample(1f).M31, 5);
    }

    [Theory]
    [InlineData("missing binding")]
    [InlineData("track indices")]
    [InlineData("transform count")]
    [InlineData("float count")]
    [InlineData("skeleton bone")]
    public void BadTracksAreRejectedBeforeSerialization(string fault)
    {
        var source = Clip();
        var anim = (DS.hkaInterleavedUncompressedAnimation)source.m_animations.Single();
        switch (fault)
        {
            case "missing binding": source.m_bindings.Clear(); break;
            case "track indices": source.m_bindings[0].m_transformTrackToBoneIndices = [0, 1]; break;
            case "transform count": anim.m_transforms.Clear(); break;
            case "float count": anim.m_numberOfFloatTracks = 1; anim.m_floats = [2f]; break;
            case "skeleton bone":
                source.m_skeletons.Add(new DS.hkaSkeleton
                {
                    m_name = "c4354", m_bones = [new() { m_name = "Master" }], m_parentIndices = [-1],
                    m_referencePose = [new() { m_rotation = Quaternion.Identity, m_scale = Vector4.One }]
                });
                source.m_bindings[0].m_transformTrackToBoneIndices = [1];
                break;
        }
        var error = Assert.Throws<InvalidDataException>(() => Port.UpgradeHavokToEr2018(Pack(source), ERPortSourceGame.DS3));
        Assert.Contains("track", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnsupportedCompressionCannotBecomeAnEmptyContainerWithANullBinding()
    {
        var source = Clip();
        var quantized = new DS.hkaQuantizedAnimation { m_type = DS.hkaAnimation.AnimationType.HK_QUANTIZED_COMPRESSED_ANIMATION };
        source.m_bindings[0].m_animation = quantized;
        source.m_animations[0] = quantized;
        var error = Assert.Throws<NotSupportedException>(() => Port.UpgradeHavokToEr2018(Pack(source), ERPortSourceGame.DS3));
        Assert.Contains(nameof(DS.hkaQuantizedAnimation), error.Message);
        Assert.Contains("interleaved", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NightreignWithTruncatedSplineBlockIsRejected()
    {
        var animation = new ER.hkaSplineCompressedAnimation
        {
            m_type = ER.hkaAnimation.AnimationType.HK_SPLINE_COMPRESSED_ANIMATION,
            m_numberOfTransformTracks = 2, m_duration = 1, m_numFrames = 2, m_frameDuration = 1,
            m_numBlocks = 1, m_maxFramesPerBlock = 2, m_blockOffsets = [0], m_data = [0, 0, 0, 0]
        };
        var container = new ER.hkaAnimationContainer
        {
            m_animations = [animation], m_bindings = [new() { m_animation = animation }]
        };
        var root = new ER.hkRootLevelContainer
        {
            m_namedVariants = [new() { m_variant = container, m_className = "hkaAnimationContainer", m_name = "Animation" }]
        };
        var bytes = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.NR), TagfileDialect.Hk2018).Write(root);
        var error = Assert.Throws<InvalidDataException>(() => Port.UpgradeHavokToEr2018(bytes, ERPortSourceGame.Nightreign));
        Assert.Contains("spline", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sekiro2016ExplainsModelOnlyOption()
    {
        var bytes = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.SDT), TagfileDialect.Hk2016)
            .Write(new Havok.hk2016.hkRootLevelContainer());
        var error = Assert.Throws<NotSupportedException>(() => Port.UpgradeHavokToEr2018(bytes, ERPortSourceGame.Sekiro));
        Assert.Contains("Sekiro", error.Message);
        Assert.Contains("2016", error.Message);
        Assert.Contains("model-only", error.Message);
    }

    [Fact]
    public void BrokenSkeletonCannotSilentlyBecomeSinglePelvisPhysics()
    {
        var error = Assert.Throws<InvalidDataException>(() => ERCharacterPhysicsBuilder.BuildErCharacterPhysicsHkx([1, 2, 3, 4], null, null));
        Assert.Contains("skeleton", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CyclicSkeletonIsRejectedAtConversion()
    {
        var source = Clip();
        source.m_skeletons.Add(new DS.hkaSkeleton
        {
            m_name = "c4354", m_parentIndices = [1, 0],
            m_bones = [new() { m_name = "Root" }, new() { m_name = "Pelvis" }],
            m_referencePose =
            [
                new() { m_rotation = Quaternion.Identity, m_scale = Vector4.One },
                new() { m_rotation = Quaternion.Identity, m_scale = Vector4.One }
            ]
        });
        var error = Assert.Throws<InvalidDataException>(() => Port.UpgradeHavokToEr2018(Pack(source), ERPortSourceGame.DS3));
        Assert.Contains("cycle", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RigidBodyMetricsUseModelSpaceVertices()
    {
        var flver = new FLVER2();
        flver.Nodes.Add(new FLVER.Node { Name = "Pelvis", ParentIndex = -1, Translation = new(0, 5, 0), Scale = new(1, 2, 1) });
        var mesh = new FLVER2.Mesh { UseBoneWeights = false, NodeIndex = 0 };
        mesh.Vertices.Add(new FLVER.Vertex(0, 0, 0) { Position = Vector3.Zero });
        mesh.Vertices.Add(new FLVER.Vertex(0, 0, 0) { Position = Vector3.UnitY });
        flver.Meshes.Add(mesh);
        var metrics = ERCharacterPhysicsBuilder.ComputeCharacterBodyMetrics(flver);
        Assert.Equal(5f, metrics.BoundsMin.Y);
        Assert.Equal(7f, metrics.BoundsMax.Y);
        Assert.Equal(1.7f, metrics.HitHeight, 5);
    }

    [Fact]
    public void RagdollPreservesScaledChildPositionsAndMapperReferences()
    {
        var rig = new ER.hkaSkeleton
        {
            m_name = "c8500", m_bones = [new() { m_name = "Pelvis" }, new() { m_name = "Spine" }],
            m_parentIndices = [-1, 0],
            m_referencePose =
            [
                new() { m_rotation = Quaternion.Identity, m_scale = new(2f, 3f, 2f, 0f) },
                new() { m_rotation = Quaternion.Identity, m_scale = Vector4.One, m_translation = Vector4.UnitY }
            ]
        };
        var bytes = ERCharacterPhysicsBuilder.BuildErCharacterPhysicsHkx(rig, null);
        var doc = HavokFile.Read(bytes, HavokProfile.ER);
        var ragdoll = Assert.Single(doc.ObjectsOf<ER.hknpRagdollData>());
        Assert.Equal(3f, ragdoll.m_bodyCinfos[1].m_position.Y);
        Assert.Equal(3f, ragdoll.m_skeleton.m_referencePose[1].m_translation.Y);
        Assert.Equal(new[] { 0, 1 }, ragdoll.m_boneToBodyMap);
        var joint = Assert.Single(ragdoll.m_constraintCinfos);
        Assert.Equal(1u, joint.m_bodyA.m_serialAndIndex);
        Assert.Equal(0u, joint.m_bodyB.m_serialAndIndex);
        var mappers = doc.ObjectsOf<ER.hkaSkeletonMapper>().Select(m => m.m_mapping).ToArray();
        Assert.Equal(2, mappers.Length);
        Assert.Same(mappers[0].m_skeletonA, mappers[1].m_skeletonB);
        Assert.Same(mappers[1].m_skeletonA, mappers[0].m_skeletonB);
    }
}
