using Andre.Formats;
using Havok;
using Havok.Files;
using Havok.Formats.Tagfile;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Editors.ParamEditor;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed class ERTaeRemapOptions
{
    public bool StripIncompatibleEvents { get; set; } = true;
    public bool RemapSoundsToFallback { get; set; } = true;
    public int FallbackSoundId { get; set; } = 999996016;
    public bool StripUnmappedVfx { get; set; } = false;
    public int FallbackFfxId { get; set; } = 0;
}

public sealed class ERTaeRemapStats
{
    public int AnimationCount { get; set; }
    public int KeptEventCount { get; set; }
    public int StrippedEventCount { get; set; }
    public int RemappedSoundCount { get; set; }
    public int RemappedVfxCount { get; set; }
    public HashSet<int> StrippedEventTypes { get; } = new();
    public HashSet<string> Warnings { get; } = new();
}

public sealed class ERCharacterParamTemplate
{
    public string Name { get; set; } = "Knight";
    public int TemplateNpcParamId { get; set; } = 30100000;
    public int TemplateThinkParamId { get; set; } = 30100000;
    public int TemplateAtkParamBaseId { get; set; } = 30100000;
}

public sealed record ERCharacterIdAllocation(
    string ChrId,
    int ChrNum,
    int NpcParamId,
    int ThinkParamId,
    int BattleGoalId,
    int BehaviorVariationId);

public sealed record ERCharacterIdConflictInfo(
    bool IsVanillaCharacter,
    bool ExistsInProject,
    bool ParamRowExists,
    bool BattleLuaExists,
    string Message);

public sealed class ERCharacterPortRequest
{
    public ERPortSourceGame SourceGame { get; set; } = ERPortSourceGame.DS3;
    public string SourceDirectory { get; set; } = "";
    public string SourceChrId { get; set; } = "";
    public string TargetChrId { get; set; } = "c8500";
    public int TargetNpcParamId { get; set; } = 85000000;
    public int TargetThinkParamId { get; set; } = 85000000;
    public int TargetBattleGoalId { get; set; } = 0;
    public bool AllowOverwriteExistingId { get; set; } = false;
    public bool AllowReplaceVanillaId { get; set; } = false;
    public ERCharacterParamTemplate ParamTemplate { get; set; } = ERCrossGameCharacterPortService.DefaultParamTemplates[1];
    public bool UpgradeHavokSkeletonAndAnims { get; set; } = true;
    public bool RemapTae { get; set; } = true;
    public ERTaeRemapOptions TaeOptions { get; set; } = new();
    public bool ScaffoldParams { get; set; } = true;
    public bool AttachAiScript { get; set; } = true;
    public bool PortSourceLuaIfPresent { get; set; } = true;
    public bool SpawnInActiveMap { get; set; } = false;
    public Vector3 SpawnPosition { get; set; } = new(0f, 0f, 6f);
}

public sealed class ERCharacterPortResult
{
    public bool Success { get; set; }
    public string TargetChrId { get; set; } = "";
    public int TargetNpcParamId { get; set; }
    public int TargetThinkParamId { get; set; }
    public int TargetBattleGoalId { get; set; }
    public int TargetBehaviorVariationId { get; set; }
    public string ChrBndVfsPath { get; set; } = "";
    public string AniBndVfsPath { get; set; } = "";
    public string BehBndVfsPath { get; set; } = "";
    public string TexBndVfsPath { get; set; } = "";
    public string LuaBndVfsPath { get; set; } = "";
    public string HksVfsPath { get; set; } = "";
    public int UpgradedSkeletonFiles { get; set; }
    public int UpgradedAnimationFiles { get; set; }
    public ERTaeRemapStats TaeStats { get; set; } = new();
    public List<string> UpdatedParams { get; } = new();
    public List<string> Notes { get; } = new();
    public List<string> Warnings { get; } = new();
    public string Error { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>
/// Milestone 5 (M5.5 / M5.6 / M5.7): Upgrades DS3 (Havok 2014) & Nightreign (Havok 2018 NR) character
/// skeletons/animations to ER Havok 2018 (TAG0), remaps TAE events/sounds/VFX to ER TAEFormat.SDT,
/// and scaffolds starter NpcParam, NpcThinkParam, AtkParam_Npc rows & AI Lua scripts.
/// </summary>
public static partial class ERCrossGameCharacterPortService
{
    public static readonly ERCharacterParamTemplate[] DefaultParamTemplates =
    [
        new() { Name = "Soldier (Godrick c4311)", TemplateNpcParamId = 43110000, TemplateThinkParamId = 43110000, TemplateAtkParamBaseId = 4310000 },
        new() { Name = "Knight (Banished c3010)", TemplateNpcParamId = 30100000, TemplateThinkParamId = 30100000, TemplateAtkParamBaseId = 3010000 },
        new() { Name = "Elite (Crucible c2500)", TemplateNpcParamId = 25000000, TemplateThinkParamId = 25000000, TemplateAtkParamBaseId = 2500000 },
        new() { Name = "Boss (Tree Sentinel c3251)", TemplateNpcParamId = 32510000, TemplateThinkParamId = 32510000, TemplateAtkParamBaseId = 3251000 }
    ];

    private static HavokProfile SourceHavokProfile(ERPortSourceGame source) => source switch
    {
        ERPortSourceGame.DS3 => HavokProfile.DS3,
        ERPortSourceGame.Nightreign => HavokProfile.NR,
        ERPortSourceGame.Sekiro => HavokProfile.SDT,
        _ => throw new NotSupportedException($"Unsupported source game for character HKX: {source}.")
    };

    public static byte[] UpgradeHavokToEr2018(
        byte[] sourceHkxBytes,
        ERPortSourceGame sourceGame,
        HavokCompendium sourceCompendium = null)
    {
        var bytes = TryUpgradeHavokAnimationToEr2018(sourceHkxBytes, sourceGame, sourceCompendium, null, "Master");
        if (bytes == null)
            throw new InvalidDataException("HKX file contains no hkaAnimationContainer variants to upgrade.");

        return bytes;
    }

    /// <summary>
    /// Upgrades an animation or skeleton HKX to ER Havok 2018 TAG0 format.
    /// Returns null for physics/ragdoll/cloth HKX files that have no <c>hkaAnimationContainer</c> variants,
    /// avoiding writing invalid empty <c>hkRootLevelContainer</c> files.
    /// </summary>
    public static byte[] TryUpgradeHavokAnimationToEr2018(
        byte[] sourceHkxBytes,
        ERPortSourceGame sourceGame,
        HavokCompendium sourceCompendium = null)
        => TryUpgradeHavokAnimationToEr2018(sourceHkxBytes, sourceGame, sourceCompendium, null, "Master");

    public static byte[] TryUpgradeHavokAnimationToEr2018(
        byte[] sourceHkxBytes,
        ERPortSourceGame sourceGame,
        HavokCompendium sourceCompendium,
        HavokCompendium targetErCompendium,
        string fallbackSkeletonName = "Master",
        string overrideSkeletonName = null,
        Havok.hk2018.hkaSkeleton targetSkeleton = null,
        Action<string> reportLoss = null)
    {
        if (sourceHkxBytes == null || sourceHkxBytes.Length == 0)
            throw new ArgumentException("Source HKX bytes cannot be empty.", nameof(sourceHkxBytes));

        var raw = DCX.Is(sourceHkxBytes) ? DCX.Decompress(sourceHkxBytes).ToArray() : sourceHkxBytes;
        var profile = SourceHavokProfile(sourceGame);
        var header = HavokFile.Sniff(raw);
        if (header.UsesCompendium && sourceCompendium?.Ids.Contains(header.CompendiumRef) != true)
            throw new InvalidDataException($"Missing HKX compendium {header.CompendiumRef}. Include the matching .compendium from the source anibnd.");
        if (header.Sdk is not (HavokSdk.Hk2014 or HavokSdk.Hk2018) || header.BigEndian)
            throw new NotSupportedException($"Unsupported {sourceGame} HKX ({header}). Use a DS3 2014 or Nightreign 2018 PC animation, or disable animation upgrade for a model-only import.");
        var doc = HavokFile.Read(raw, profile, sourceCompendium);

        Havok.hk2018.hkRootLevelContainer erRoot;
        if (doc.Root is Havok.hk2014.hkRootLevelContainer hk14Root)
        {
            foreach (var variant in hk14Root.m_namedVariants.Where(v => v.m_variant is not Havok.hk2014.hkaAnimationContainer))
                reportLoss?.Invoke($"Dropped non-animation variant {variant.m_className}.");
            erRoot = ConvertHk2014RootToHk2018(hk14Root, fallbackSkeletonName, overrideSkeletonName);
        }
        else if (doc.Root is Havok.hk2018.hkRootLevelContainer hk18Root)
        {
            foreach (var variant in hk18Root.m_namedVariants.Where(v => v.m_variant is not Havok.hk2018.hkaAnimationContainer))
                reportLoss?.Invoke($"Dropped non-animation variant {variant.m_className}.");
            // Clone into fresh ER hk2018 instances so no NR compendium/TYPE metadata sticks
            erRoot = CloneHk2018RootCleanly(hk18Root, fallbackSkeletonName, overrideSkeletonName);
        }
        else
        {
            throw new NotSupportedException($"Unsupported Havok root type '{doc.Root.GetType().FullName}' for ER upgrade.");
        }

        if (erRoot.m_namedVariants.Count == 0)
            return null;

        foreach (var variant in erRoot.m_namedVariants)
            ERCharacterHavokValidator.Validate((Havok.hk2018.hkaAnimationContainer)variant.m_variant, targetSkeleton);

        var serializer = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018);
        if (targetErCompendium != null)
            serializer.LoadCompendium(targetErCompendium);
        return serializer.Write(erRoot);
    }

    public static Havok.hk2018.hkRootLevelContainer ConvertHk2014RootToHk2018(
        Havok.hk2014.hkRootLevelContainer src,
        string fallbackSkeletonName = "Master",
        string overrideSkeletonName = null)
    {
        ArgumentNullException.ThrowIfNull(src);
        var dst = new Havok.hk2018.hkRootLevelContainer();

        foreach (var variant in src.m_namedVariants)
        {
            if (variant.m_variant is Havok.hk2014.hkaAnimationContainer srcAnimContainer)
            {
                var dstAnimContainer = ConvertAnimContainer2014To2018(srcAnimContainer, fallbackSkeletonName, overrideSkeletonName);
                dst.m_namedVariants.Add(new Havok.hk2018.hkRootLevelContainer.NamedVariant
                {
                    m_name = variant.m_name ?? "Merged Animation Container",
                    m_className = "hkaAnimationContainer",
                    m_variant = dstAnimContainer
                });
            }
        }

        return dst;
    }

    private static Havok.hk2018.hkaAnimationContainer ConvertAnimContainer2014To2018(
        Havok.hk2014.hkaAnimationContainer src,
        string fallbackSkeletonName = "Master",
        string overrideSkeletonName = null)
    {
        var dst = new Havok.hk2018.hkaAnimationContainer();
        var animMap = new Dictionary<Havok.hk2014.hkaAnimation, Havok.hk2018.hkaAnimation>(ReferenceEqualityComparer.Instance);

        foreach (var skel in src.m_skeletons)
        {
            if (skel == null) throw new InvalidDataException("Missing source skeleton.");
            var erSkel = new Havok.hk2018.hkaSkeleton
            {
                m_name = !string.IsNullOrWhiteSpace(overrideSkeletonName) ? overrideSkeletonName : skel.m_name,
                m_parentIndices = new List<short>(skel.m_parentIndices),
                m_referenceFloats = new List<float>(skel.m_referenceFloats),
                m_floatSlots = new List<string>(skel.m_floatSlots)
            };

            foreach (var b in skel.m_bones)
            {
                erSkel.m_bones.Add(new Havok.hk2018.hkaBone
                {
                    m_name = b.m_name,
                    m_lockTranslation = b.m_lockTranslation
                });
            }

            foreach (var rp in skel.m_referencePose)
            {
                erSkel.m_referencePose.Add(new Havok.hk2018.hkQsTransform
                {
                    m_translation = rp.m_translation,
                    m_rotation = rp.m_rotation,
                    m_scale = rp.m_scale
                });
            }

            foreach (var part in skel.m_partitions)
            {
                erSkel.m_partitions.Add(new Havok.hk2018.hkaSkeleton.Partition
                {
                    m_name = part.m_name,
                    m_startBoneIndex = part.m_startBoneIndex,
                    m_numBones = part.m_numBones
                });
            }

            dst.m_skeletons.Add(erSkel);
        }

        foreach (var anim in src.m_animations)
        {
            if (anim == null) throw new InvalidDataException("Missing source animation.");
            var erAnim = ConvertAnimation2014To2018(anim);
            animMap[anim] = erAnim;
            dst.m_animations.Add(erAnim);
        }

        foreach (var binding in src.m_bindings)
        {
            if (binding?.m_animation == null)
                throw new InvalidDataException("Animation track binding is missing its clip.");
            if (!animMap.TryGetValue(binding.m_animation, out var boundAnim))
            {
                boundAnim = ConvertAnimation2014To2018(binding.m_animation);
                animMap[binding.m_animation] = boundAnim;
                dst.m_animations.Add(boundAnim);
            }

            dst.m_bindings.Add(new Havok.hk2018.hkaAnimationBinding
            {
                m_originalSkeletonName = !string.IsNullOrWhiteSpace(overrideSkeletonName)
                    ? overrideSkeletonName
                    : (string.IsNullOrWhiteSpace(binding.m_originalSkeletonName) ? fallbackSkeletonName : binding.m_originalSkeletonName),
                m_animation = boundAnim,
                m_transformTrackToBoneIndices = new List<short>(binding.m_transformTrackToBoneIndices),
                m_floatTrackToFloatSlotIndices = new List<short>(binding.m_floatTrackToFloatSlotIndices),
                m_partitionIndices = new List<short>(binding.m_partitionIndices),
                m_blendHint = (Havok.hk2018.hkaAnimationBinding.BlendHint)(int)binding.m_blendHint
            });
        }

        return dst;
    }

    private static Havok.hk2018.hkaAnimation ConvertAnimation2014To2018(Havok.hk2014.hkaAnimation src)
    {
        if (src.m_extractedMotion is not (null or Havok.hk2014.hkaDefaultAnimatedReferenceFrame))
            throw new NotSupportedException($"Unsupported root motion {src.m_extractedMotion.GetType().Name}. Supply hkaDefaultAnimatedReferenceFrame.");
        Havok.hk2018.hkaAnimatedReferenceFrame erMotion = null;
        if (src.m_extractedMotion is Havok.hk2014.hkaDefaultAnimatedReferenceFrame srcMotion)
        {
            erMotion = new Havok.hk2018.hkaDefaultAnimatedReferenceFrame
            {
                m_up = srcMotion.m_up,
                m_forward = srcMotion.m_forward,
                m_duration = srcMotion.m_duration,
                m_referenceFrameSamples = new List<Vector4>(srcMotion.m_referenceFrameSamples)
            };
        }

        var erTracks = new List<Havok.hk2018.hkaAnnotationTrack>();
        foreach (var t in src.m_annotationTracks)
        {
            var nt = new Havok.hk2018.hkaAnnotationTrack { m_trackName = t.m_trackName };
            foreach (var a in t.m_annotations)
            {
                nt.m_annotations.Add(new Havok.hk2018.hkaAnnotationTrack.Annotation
                {
                    m_time = a.m_time,
                    m_text = a.m_text
                });
            }
            erTracks.Add(nt);
        }

        if (src is Havok.hk2014.hkaSplineCompressedAnimation spline)
        {
            return new Havok.hk2018.hkaSplineCompressedAnimation
            {
                m_type = (Havok.hk2018.hkaAnimation.AnimationType)(int)spline.m_type,
                m_duration = spline.m_duration,
                m_numberOfTransformTracks = spline.m_numberOfTransformTracks,
                m_numberOfFloatTracks = spline.m_numberOfFloatTracks,
                m_extractedMotion = erMotion,
                m_annotationTracks = erTracks,
                m_numFrames = spline.m_numFrames,
                m_numBlocks = spline.m_numBlocks,
                m_maxFramesPerBlock = spline.m_maxFramesPerBlock,
                m_maskAndQuantizationSize = spline.m_maskAndQuantizationSize,
                m_blockDuration = spline.m_blockDuration,
                m_blockInverseDuration = spline.m_blockInverseDuration,
                m_frameDuration = spline.m_frameDuration,
                m_blockOffsets = new List<uint>(spline.m_blockOffsets),
                m_floatBlockOffsets = new List<uint>(spline.m_floatBlockOffsets),
                m_transformOffsets = new List<uint>(spline.m_transformOffsets),
                m_floatOffsets = new List<uint>(spline.m_floatOffsets),
                m_data = new List<byte>(spline.m_data),
                m_endian = spline.m_endian
            };
        }

        if (src is Havok.hk2014.hkaInterleavedUncompressedAnimation interleaved)
        {
            var dst = new Havok.hk2018.hkaInterleavedUncompressedAnimation
            {
                m_type = (Havok.hk2018.hkaAnimation.AnimationType)(int)interleaved.m_type,
                m_duration = interleaved.m_duration,
                m_numberOfTransformTracks = interleaved.m_numberOfTransformTracks,
                m_numberOfFloatTracks = interleaved.m_numberOfFloatTracks,
                m_extractedMotion = erMotion,
                m_annotationTracks = erTracks,
                m_floats = new List<float>(interleaved.m_floats)
            };
            foreach (var tr in interleaved.m_transforms)
            {
                dst.m_transforms.Add(new Havok.hk2018.hkQsTransform
                {
                    m_translation = tr.m_translation,
                    m_rotation = tr.m_rotation,
                    m_scale = tr.m_scale
                });
            }
            return dst;
        }

        throw new NotSupportedException($"Unsupported DS3 animation {src.GetType().Name}. Supply a spline or interleaved animation.");
    }

    private static Havok.hk2018.hkRootLevelContainer CloneHk2018RootCleanly(
        Havok.hk2018.hkRootLevelContainer src,
        string fallbackSkeletonName = "Master",
        string overrideSkeletonName = null)
    {
        var dst = new Havok.hk2018.hkRootLevelContainer();
        foreach (var variant in src.m_namedVariants)
        {
            if (variant.m_variant is Havok.hk2018.hkaAnimationContainer srcAnim)
            {
                var dstAnim = new Havok.hk2018.hkaAnimationContainer();
                var animMap = new Dictionary<Havok.hk2018.hkaAnimation, Havok.hk2018.hkaAnimation>(ReferenceEqualityComparer.Instance);

                foreach (var skel in srcAnim.m_skeletons)
                {
                    if (skel == null) throw new InvalidDataException("Missing source skeleton.");
                    var erSkel = new Havok.hk2018.hkaSkeleton
                    {
                        m_name = !string.IsNullOrWhiteSpace(overrideSkeletonName) ? overrideSkeletonName : skel.m_name,
                        m_parentIndices = new List<short>(skel.m_parentIndices),
                        m_referenceFloats = new List<float>(skel.m_referenceFloats),
                        m_floatSlots = new List<string>(skel.m_floatSlots)
                    };
                    foreach (var b in skel.m_bones)
                        erSkel.m_bones.Add(new Havok.hk2018.hkaBone { m_name = b.m_name, m_lockTranslation = b.m_lockTranslation });
                    foreach (var rp in skel.m_referencePose)
                        erSkel.m_referencePose.Add(new Havok.hk2018.hkQsTransform { m_translation = rp.m_translation, m_rotation = rp.m_rotation, m_scale = rp.m_scale });
                    foreach (var part in skel.m_partitions)
                        erSkel.m_partitions.Add(new Havok.hk2018.hkaSkeleton.Partition { m_name = part.m_name, m_startBoneIndex = part.m_startBoneIndex, m_numBones = part.m_numBones });
                    dstAnim.m_skeletons.Add(erSkel);
                }

                foreach (var anim in srcAnim.m_animations)
                {
                    if (anim == null) throw new InvalidDataException("Missing source animation.");
                    var cloned = CloneHk2018Animation(anim);
                    animMap[anim] = cloned;
                    dstAnim.m_animations.Add(cloned);
                }

                foreach (var binding in srcAnim.m_bindings)
                {
                    if (binding?.m_animation == null)
                        throw new InvalidDataException("Animation track binding is missing its clip.");
                    if (!animMap.TryGetValue(binding.m_animation, out var boundAnim))
                    {
                        boundAnim = CloneHk2018Animation(binding.m_animation);
                        animMap[binding.m_animation] = boundAnim;
                        dstAnim.m_animations.Add(boundAnim);
                    }

                    dstAnim.m_bindings.Add(new Havok.hk2018.hkaAnimationBinding
                    {
                        m_originalSkeletonName = !string.IsNullOrWhiteSpace(overrideSkeletonName)
                            ? overrideSkeletonName
                            : (string.IsNullOrWhiteSpace(binding.m_originalSkeletonName) ? fallbackSkeletonName : binding.m_originalSkeletonName),
                        m_animation = boundAnim,
                        m_transformTrackToBoneIndices = new List<short>(binding.m_transformTrackToBoneIndices),
                        m_floatTrackToFloatSlotIndices = new List<short>(binding.m_floatTrackToFloatSlotIndices),
                        m_partitionIndices = new List<short>(binding.m_partitionIndices),
                        m_blendHint = binding.m_blendHint
                    });
                }

                dst.m_namedVariants.Add(new Havok.hk2018.hkRootLevelContainer.NamedVariant
                {
                    m_name = variant.m_name ?? "Merged Animation Container",
                    m_className = "hkaAnimationContainer",
                    m_variant = dstAnim
                });
            }
        }
        return dst;
    }

    private static Havok.hk2018.hkaAnimation CloneHk2018Animation(Havok.hk2018.hkaAnimation src)
    {
        if (src.m_extractedMotion is not (null or Havok.hk2018.hkaDefaultAnimatedReferenceFrame))
            throw new NotSupportedException($"Unsupported root motion {src.m_extractedMotion.GetType().Name}. Supply hkaDefaultAnimatedReferenceFrame.");
        Havok.hk2018.hkaAnimatedReferenceFrame erMotion = null;
        if (src.m_extractedMotion is Havok.hk2018.hkaDefaultAnimatedReferenceFrame srcMotion)
        {
            erMotion = new Havok.hk2018.hkaDefaultAnimatedReferenceFrame
            {
                m_up = srcMotion.m_up,
                m_forward = srcMotion.m_forward,
                m_duration = srcMotion.m_duration,
                m_referenceFrameSamples = new List<Vector4>(srcMotion.m_referenceFrameSamples)
            };
        }

        var erTracks = new List<Havok.hk2018.hkaAnnotationTrack>();
        foreach (var t in src.m_annotationTracks)
        {
            var nt = new Havok.hk2018.hkaAnnotationTrack { m_trackName = t.m_trackName };
            foreach (var a in t.m_annotations)
                nt.m_annotations.Add(new Havok.hk2018.hkaAnnotationTrack.Annotation { m_time = a.m_time, m_text = a.m_text });
            erTracks.Add(nt);
        }

        if (src is Havok.hk2018.hkaSplineCompressedAnimation spline)
        {
            return new Havok.hk2018.hkaSplineCompressedAnimation
            {
                m_type = spline.m_type,
                m_duration = spline.m_duration,
                m_numberOfTransformTracks = spline.m_numberOfTransformTracks,
                m_numberOfFloatTracks = spline.m_numberOfFloatTracks,
                m_extractedMotion = erMotion,
                m_annotationTracks = erTracks,
                m_numFrames = spline.m_numFrames,
                m_numBlocks = spline.m_numBlocks,
                m_maxFramesPerBlock = spline.m_maxFramesPerBlock,
                m_maskAndQuantizationSize = spline.m_maskAndQuantizationSize,
                m_blockDuration = spline.m_blockDuration,
                m_blockInverseDuration = spline.m_blockInverseDuration,
                m_frameDuration = spline.m_frameDuration,
                m_blockOffsets = new List<uint>(spline.m_blockOffsets),
                m_floatBlockOffsets = new List<uint>(spline.m_floatBlockOffsets),
                m_transformOffsets = new List<uint>(spline.m_transformOffsets),
                m_floatOffsets = new List<uint>(spline.m_floatOffsets),
                m_data = new List<byte>(spline.m_data),
                m_endian = spline.m_endian
            };
        }

        if (src is Havok.hk2018.hkaInterleavedUncompressedAnimation interleaved)
        {
            var dst = new Havok.hk2018.hkaInterleavedUncompressedAnimation
            {
                m_type = interleaved.m_type,
                m_duration = interleaved.m_duration,
                m_numberOfTransformTracks = interleaved.m_numberOfTransformTracks,
                m_numberOfFloatTracks = interleaved.m_numberOfFloatTracks,
                m_extractedMotion = erMotion,
                m_annotationTracks = erTracks,
                m_floats = new List<float>(interleaved.m_floats)
            };
            foreach (var tr in interleaved.m_transforms)
                dst.m_transforms.Add(new Havok.hk2018.hkQsTransform { m_translation = tr.m_translation, m_rotation = tr.m_rotation, m_scale = tr.m_scale });
            return dst;
        }

        throw new NotSupportedException($"Unsupported Nightreign animation {src.GetType().Name}. Supply a spline or interleaved animation.");
    }

    public static List<string> ScaffoldEnemyParams(
        IReadOnlyDictionary<string, Param> paramsByName,
        string targetChrId,
        int targetNpcParamId,
        int targetThinkParamId,
        ERCharacterParamTemplate template,
        Action<Param> onParamModified = null,
        IReadOnlyCollection<int> usedModelMasks = null,
        ERCharacterBodyMetrics bodyMetrics = null,
        IReadOnlyCollection<int> taeAttackJudgeIds = null,
        int? battleGoalIdOverride = null)
    {
        var updated = new List<string>();
        if (paramsByName == null || paramsByName.Count == 0)
            return updated;

        template ??= DefaultParamTemplates[1];
        var normChr = NormalizeChrId(targetChrId);
        int chrNum = int.TryParse(normChr.TrimStart('c'), out int parsed) ? parsed : 8500;
        int templateChrNum = template.TemplateNpcParamId > 0 ? template.TemplateNpcParamId / 10000 : 3010;
        if (templateChrNum <= 0)
            templateChrNum = 3010;

        int behaviorVarId = chrNum * 10;
        var sortedJudgeIds = (taeAttackJudgeIds ?? Array.Empty<int>())
            .Where(id => id >= 0 && id < 1000)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        bool canScaffoldAttacks = sortedJudgeIds.Count > 0
            && paramsByName.TryGetValue("BehaviorParam", out var behaviorParam)
            && paramsByName.TryGetValue("AtkParam_Npc", out var atkParam)
            && behaviorParam.Rows.Count > 0
            && atkParam.Rows.Count > 0;

        int legacyRequestedVariationId = chrNum * 100;
        bool hasLegacyBehaviorNpcRows = !canScaffoldAttacks
            && paramsByName.TryGetValue("BehaviorParam_NPC", out var legacyBehaviorParam)
            && legacyBehaviorParam.Rows.Any(r => r.ID >= legacyRequestedVariationId * 1000 && r.ID < (legacyRequestedVariationId + 1) * 1000);

        if (paramsByName.TryGetValue("NpcParam", out var npcParam))
        {
            var row = GetOrCreateClonedRow(npcParam, targetNpcParamId, $"Ported {normChr}", template.TemplateNpcParamId);

            // Clear vanilla retargeting / shared anim/texture overrides so ported skeletons never index into another ER chr's rig or textures
            SetCellIfExists(row, "RetargetReferenceChrId", -1);
            SetCellIfExists(row, "normalChangeTexChrId", -1);
            SetCellIfExists(row, "normalChangeAnimChrId", -1);
            SetCellIfExists(row, "isGhost", (byte)0);
            SetCellIfExists(row, "isCrowd", (byte)0);
            SetCellIfExists(row, "spEffectID0", 5400);
            SetCellIfExists(row, "spEffectID2", 0);

            if (canScaffoldAttacks)
            {
                SetCellIfExists(row, "behaviorVariationId", behaviorVarId);
            }
            else if (hasLegacyBehaviorNpcRows)
            {
                SetCellIfExists(row, "behaviorVariationId", legacyRequestedVariationId);
            }

            if (bodyMetrics != null)
            {
                SetCellIfExists(row, "hitHeight", bodyMetrics.HitHeight);
                SetCellIfExists(row, "hitRadius", bodyMetrics.HitRadius);
                SetCellIfExists(row, "chrHitHeight", bodyMetrics.ChrHitHeight);
                SetCellIfExists(row, "chrHitRadius", bodyMetrics.ChrHitRadius);
                SetCellIfExists(row, "hitYOffset", 0.0f);
                SetCellIfExists(row, "hitStopType", bodyMetrics.HitStopType);
                SetCellIfExists(row, "lockDist", bodyMetrics.LockDist);
                if (bodyMetrics.LockGazePoint0 >= 0)
                    SetCellIfExists(row, "lockGazePoint0", bodyMetrics.LockGazePoint0);
                if (bodyMetrics.LockGazePoint1 >= 0)
                    SetCellIfExists(row, "lockGazePoint1", bodyMetrics.LockGazePoint1);
            }

            if (usedModelMasks != null && usedModelMasks.Count > 0)
            {
                for (int mask = 0; mask < 32; mask++)
                    SetCellIfExists(row, $"modelDispMask{mask}", (byte)(usedModelMasks.Contains(mask) ? 1 : 0));
            }
            else
            {
                SetCellIfExists(row, "modelDispMask0", (byte)1);
                SetCellIfExists(row, "modelDispMask1", (byte)1);
            }

            onParamModified?.Invoke(npcParam);
            updated.Add($"NpcParam[{targetNpcParamId}]");
        }

        if (paramsByName.TryGetValue("ChrModelParam", out var chrModelParam))
        {
            var cmpRow = GetOrCreateClonedRow(chrModelParam, chrNum, $"Ported {normChr}", templateChrNum);
            SetCellIfExists(cmpRow, "disableParam_NT", (byte)0);
            EnsureNonZeroCell(cmpRow, "modelMemoryType", (byte)3);
            EnsureNonZeroCell(cmpRow, "texMemoryType", (byte)3);
            EnsureNonZeroCell(cmpRow, "cameraDitherFadeId", (short)101);
            EnsureNonZeroCell(cmpRow, "reportAnimMemSizeMb", 12.0f);

            onParamModified?.Invoke(chrModelParam);
            updated.Add($"ChrModelParam[{chrNum}]");
        }

        if (paramsByName.TryGetValue("NpcThinkParam", out var thinkParam))
        {
            int battleGoalId = battleGoalIdOverride ?? (chrNum * 100);
            var row = GetOrCreateClonedRow(thinkParam, targetThinkParamId, $"Ported {normChr} AI", template.TemplateThinkParamId);
            SetCellIfExists(row, "logicId", 10000);
            SetCellIfExists(row, "battleGoalID", battleGoalId);
            SetCellIfExists(row, "enableWeaponOnOff", (byte)0);
            SetCellIfExists(row, "weaponOffSpecialEffectId", -1);
            SetCellIfExists(row, "weaponOnSpecialEffectId", -1);
            SetCellIfExists(row, "weaponOffAnimId", -1);
            SetCellIfExists(row, "weaponOnAnimId", -1);
            SetCellIfExists(row, "isGuard_Act", (byte)0);
            SetCellIfExists(row, "enableJumpMove", (byte)0);
            SetCellIfExists(row, "enableJumpMove_onBattle", (byte)0);
            SetCellIfExists(row, "enableNaviFlg_Ladder", (byte)0);
            SetCellIfExists(row, "enableNaviFlg_Door", (byte)0);
            SetCellIfExists(row, "eye_dist", (ushort)60);
            SetCellIfExists(row, "eye_angX", (byte)60);
            SetCellIfExists(row, "eye_angY", (byte)90);
            SetCellIfExists(row, "ear_dist", 15.0f);
            SetCellIfExists(row, "BattleStartDist", (ushort)15);
            SetCellIfExists(row, "disableDark", (byte)1);
            SetCellIfExists(row, "maxBackhomeDist", (ushort)999);
            SetCellIfExists(row, "backhomeDist", (ushort)300);
            SetCellIfExists(row, "backhomeBattleDist", (ushort)200);
            SetCellIfExists(row, "SightTargetForgetTime", 30.0f);
            SetCellIfExists(row, "MemoryTargetForgetTime", 30.0f);

            onParamModified?.Invoke(thinkParam);
            updated.Add($"NpcThinkParam[{targetThinkParamId}]");
        }

        if (canScaffoldAttacks
            && paramsByName.TryGetValue("BehaviorParam", out var bpParam)
            && paramsByName.TryGetValue("AtkParam_Npc", out var atkNpcParam))
        {
            // Shared variants (notably c4311 -> c4310) do not derive their attack IDs from the model number.
            int variation = Convert.ToInt32(npcParam?[template.TemplateNpcParamId]?["behaviorVariationId"]?.Value);
            if (variation <= 0) variation = templateChrNum * 10;
            int templateBase = checked(200000000 + variation * 1000);
            var melee = bpParam.Rows.Where(r => r.ID >= templateBase && r.ID < templateBase + 1000
                && Convert.ToInt32(r["refType"].Value.Value) == 0).OrderByDescending(r => r.ID == templateBase + 100).FirstOrDefault();
            if (melee == null)
                throw new InvalidDataException($"No ER melee BehaviorParam for variation {variation}. Choose another NPC template.");
            int resolvedBehTmpl = melee.ID;
            int resolvedAtkTmpl = Convert.ToInt32(melee["refId"].Value.Value);
            if (resolvedAtkTmpl <= 0) resolvedAtkTmpl = template.TemplateAtkParamBaseId + 100;
            if (!atkNpcParam.ContainsRow(resolvedAtkTmpl))
                throw new InvalidDataException($"BehaviorParam[{resolvedBehTmpl}] requires missing AtkParam_Npc[{resolvedAtkTmpl}].");
            float scaledHitRadius = bodyMetrics != null ? Math.Clamp(bodyMetrics.HitRadius * 0.65f, 0.5f, 2.2f) : -1f;

            foreach (int judgeId in sortedJudgeIds)
            {
                int atkId = chrNum * 1000 + judgeId;
                var atkRow = GetOrCreateClonedRow(atkNpcParam, atkId, $"Ported {normChr} Atk {judgeId}", resolvedAtkTmpl);
                if (scaledHitRadius > 0f)
                {
                    var existingR0 = atkRow["hit0_Radius"];
                    if (existingR0.HasValue && Convert.ToSingle(existingR0.Value.Value, CultureInfo.InvariantCulture) > 0.05f)
                        SetCellIfExists(atkRow, "hit0_Radius", scaledHitRadius);
                }

                int behId = 200000000 + behaviorVarId * 1000 + judgeId;
                var behRow = GetOrCreateClonedRow(bpParam, behId, $"Ported {normChr} Beh {judgeId}", resolvedBehTmpl);
                SetCellIfExists(behRow, "variationId", behaviorVarId);
                SetCellIfExists(behRow, "behaviorJudgeId", judgeId);
                SetCellIfExists(behRow, "refType", (byte)0);
                SetCellIfExists(behRow, "refId", atkId);
            }

            onParamModified?.Invoke(atkNpcParam);
            onParamModified?.Invoke(bpParam);
            updated.Add($"AtkParam_Npc[{sortedJudgeIds.Count}]");
            updated.Add($"BehaviorParam[{sortedJudgeIds.Count}]");
        }
        else if (hasLegacyBehaviorNpcRows && paramsByName.TryGetValue("AtkParam_Npc", out var legacyAtkParam))
        {
            int targetAtkBase = legacyRequestedVariationId * 1000;
            int srcAtkBase = template.TemplateAtkParamBaseId > 0 ? template.TemplateAtkParamBaseId * 1000 : 301000000;
            for (int i = 0; i < 3; i++)
            {
                int rowId = targetAtkBase + i;
                int tmplId = srcAtkBase + i;
                GetOrCreateClonedRow(legacyAtkParam, rowId, $"Ported {normChr} Atk {i}", tmplId);
                updated.Add($"AtkParam_Npc[{rowId}]");
            }
            onParamModified?.Invoke(legacyAtkParam);
        }

        return updated;
    }

    public static ERCharacterIdAllocation AllocateNextFreeCustomChrId(ProjectEntry erProject, int startChrNum = 8500)
    {
        for (int n = Math.Clamp(startChrNum, 8000, 9899); n <= 9899; n++)
        {
            var id = $"c{n:D4}";
            var conflict = CheckTargetChrIdConflict(erProject, id, n * 10000, n * 10000, n * 100);
            if (!conflict.IsVanillaCharacter && !conflict.ExistsInProject && !conflict.ParamRowExists)
                return new(id, n, n * 10000, n * 10000, n * 100, n * 10);
        }
        throw new InvalidOperationException("No free custom ID in the requested range through c9899. Choose another starting ID.");
    }

    public static ERCharacterIdConflictInfo CheckTargetChrIdConflict(
        ProjectEntry erProject, string targetChrId, int npcParamId, int thinkParamId, int battleGoalId)
    {
        var id = NormalizeChrId(targetChrId);
        if (id.Length == 0 || npcParamId <= 0 || thinkParamId <= 0 || battleGoalId is < 0 or > 999999)
            return new(false, false, false, false, "Enter a four-digit ChrID, positive param IDs and a goal ID from 1 to 999999 (0 derives it).");

        int n = int.Parse(id[1..], CultureInfo.InvariantCulture);
        int goal = battleGoalId == 0 ? n * 100 : battleGoalId;
        var lua = $"/script/{goal:D6}_battle.luabnd.dcx";
        string[] files = [$"/chr/{id}.chrbnd.dcx", $"/chr/{id}.anibnd.dcx", $"/chr/{id}.behbnd.dcx",
            $"/chr/{id}_h.texbnd.dcx", $"/chr/{id}_l.texbnd.dcx", $"/chr/{id}.texbnd.dcx", $"/action/script/{id}.hks", lua];
        var vanilla = erProject?.VFS?.VanillaFS;
        var project = erProject?.VFS?.ProjectFS;
        bool occupied = project != null && (files.Any(path => project.FileExists(path)) || project.FileExists(ERPortedEnemy.PathFor(id)));
        var banks = erProject?.Handler?.ParamData;
        bool HasRows(IReadOnlyDictionary<string, Param> tables)
        {
            if (tables == null) return false;
            return (tables.TryGetValue("ChrModelParam", out var model) && model.ContainsRow(n))
                || (tables.TryGetValue("NpcParam", out var npc) && npc.ContainsRow(npcParamId))
                || (tables.TryGetValue("NpcThinkParam", out var think) && (think.ContainsRow(thinkParamId)
                    || think.Rows.Any(r => r["battleGoalID"] is { } cell && Convert.ToInt32(cell.Value) == goal)))
                || (tables.TryGetValue("BehaviorParam", out var beh) && beh.Rows.Any(r => r.ID / 1000 == 200000 + n * 10))
                || (tables.TryGetValue("AtkParam_Npc", out var atk) && atk.Rows.Any(r => r.ID / 1000 == n));
        }
        bool stock = (vanilla != null && files.Any(path => vanilla.FileExists(path))) || HasRows(banks?.VanillaBank?.Params);
        bool rows = HasRows(banks?.PrimaryBank?.Params);
        var message = stock ? $"Refused to replace vanilla ER data for {id} or goal {goal}. Choose Auto Next Free ID."
            : occupied || rows ? $"A file or param row for {id} / goal {goal} already exists. Pick a free ID or overwrite the same M5 import."
            : $"Available: {id} (NPC {npcParamId}, Think {thinkParamId}, Goal {goal}).";
        return new(stock, occupied, rows, project?.FileExists(lua) == true, message);
    }

    private static (List<(string Name, TPF Tpf)> High, List<(string Name, TPF Tpf)> Low)
        ResolveCharacterTextures(ERCrossGameSourceMount mount, string srcChr,
            List<(string Name, TPF Tpf)> embedded, HashSet<string> references,
            ERCharacterPortResult result, System.Threading.CancellationToken token)
    {
        List<(string Name, TPF Tpf)> Read(string file)
        {
            token.ThrowIfCancellationRequested();
            var path = $"/chr/{file}.dcx";
            var bytes = mount.ReadFileBytes(path);
            if (bytes == null) return [];
            try
            {
                return ERCrossGameFlverMaterialConverter.ExtractAndNormalizeTpfsFromBinder(bytes, out _);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Cannot read character textures from '{path}': {ex.Message}", ex);
            }
        }

        var high = Read($"{srcChr}_h.texbnd");
        var low = Read($"{srcChr}_l.texbnd");
        var common = Read($"{srcChr}.texbnd");
        high.AddRange(common);
        low.AddRange(common);
        high.AddRange(embedded);
        low.AddRange(embedded);

        // DS3 c5010 references c5019_* in an independent texture binder. Follow the
        // converted samplers before falling back to a variant's conventional base ID.
        var missing = new HashSet<string>(references, StringComparer.OrdinalIgnoreCase);
        missing.ExceptWith(high.Concat(low).SelectMany(p => p.Tpf.Textures).Select(t => t.Name));
        var owners = missing.Where(s => s.Length >= 5 && s[0] is 'c' or 'C' && s[1..5].All(char.IsAsciiDigit))
            .Select(s => s[..5].ToLowerInvariant()).Distinct().Order().ToList();
        var baseChr = srcChr[..4] + "0";
        if (srcChr != baseChr && !owners.Contains(baseChr))
            owners.Add(baseChr);

        foreach (var owner in owners)
        {
            if (missing.Count == 0) break;
            if (owner == srcChr) continue;
            var needed = missing.Where(s => owner == baseChr || s.StartsWith(owner, StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (needed.Count == 0) continue;

            // A shared package can contain many unrelated characters. Only take referenced
            // names, including their low-detail counterparts, without replacing local data.
            void AddShared(string file, bool useHigh, bool useLow)
            {
                foreach (var (name, tpf) in Read(file))
                {
                    var selected = tpf.Textures.Where(t => needed.Contains(
                        t.Name.EndsWith("_l", StringComparison.OrdinalIgnoreCase) ? t.Name[..^2] : t.Name)).ToList();
                    if (selected.Count == 0) continue;
                    var package = (name, new TPF { Textures = selected });
                    if (useHigh) high.Add(package);
                    if (useLow) low.Add(package);
                    missing.ExceptWith(selected.Select(t => t.Name));
                }
            }

            int before = missing.Count;
            AddShared($"{owner}_h.texbnd", true, false);
            AddShared($"{owner}_l.texbnd", false, true);
            AddShared($"{owner}.texbnd", true, true);
            if (missing.Overlaps(needed))
                AddShared($"{owner}.chrbnd", true, true);
            if (missing.Count < before)
                result.Notes.Add($"Resolved {before - missing.Count} shared texture(s) from {owner} for {srcChr}.");
        }
        return (high, low);
    }

    public static ERCharacterPortResult PortEnemyToEldenRing(
        ProjectEntry erProject,
        ERCharacterPortRequest request,
        MapEditorView activeMapView = null,
        MapContainer activeMap = null,
        Action<Action> publish = null,
        System.Threading.CancellationToken token = default)
    {
        var result = new ERCharacterPortResult();
        if (erProject?.VFS?.ProjectFS == null || erProject.Locator == null || request == null)
        {
            result.Error = "No active writable Elden Ring project loaded.";
            return result;
        }

        var srcChr = NormalizeChrId(request.SourceChrId);
        var dstChr = NormalizeChrId(request.TargetChrId);
        if (string.IsNullOrEmpty(srcChr) || string.IsNullOrEmpty(dstChr))
        {
            result.Error = "Both Source ChrId and Target ChrId must be valid (e.g. c3010 -> c8500).";
            return result;
        }

        int chrNum = int.Parse(dstChr[1..], CultureInfo.InvariantCulture);
        int battleGoalId = request.TargetBattleGoalId == 0 ? chrNum * 100 : request.TargetBattleGoalId;
        if (request.TargetNpcParamId <= 0 || request.TargetThinkParamId <= 0 || battleGoalId is <= 0 or > 999999)
        {
            result.Error = "Enter positive NPC and think IDs and a battle goal between 1 and 999999.";
            return result;
        }

        try
        {
            var conflict = CheckTargetChrIdConflict(erProject, dstChr, request.TargetNpcParamId, request.TargetThinkParamId, battleGoalId);
            var prior = ERPortedEnemy.Read(erProject, dstChr);
            if (conflict.IsVanillaCharacter || ((conflict.ExistsInProject || conflict.ParamRowExists)
                && (!request.AllowOverwriteExistingId || prior == null || prior.NpcId != request.TargetNpcParamId
                    || prior.ThinkId != request.TargetThinkParamId || prior.Goal != battleGoalId)))
                throw new InvalidOperationException(conflict.Message);
            if (request.SpawnInActiveMap && (activeMap == null || activeMapView == null || activeMapView.Project != erProject))
                throw new InvalidOperationException("Select a loaded ER map before requesting a spawn.");
            if ((!request.UpgradeHavokSkeletonAndAnims || !request.RemapTae) && (request.AttachAiScript || request.ScaffoldParams || request.SpawnInActiveMap))
                throw new InvalidOperationException("Enable Havok and TAE conversion for gameplay, or disable params, AI and spawn for a model-only export.");
            if (request.SpawnInActiveMap && !request.ScaffoldParams)
                throw new InvalidOperationException("Enable param scaffolding before spawning a new enemy.");
            if (request.ScaffoldParams && !request.AttachAiScript)
                throw new InvalidOperationException("Enable the ER battle goal so the new think row has a registered script.");

            var batch = new ERPortFileBatch(erProject, prior != null && request.AllowOverwriteExistingId);
            using var mount = ERCrossGameSourceMount.Open(request.SourceGame, request.SourceDirectory, token);
            batch.RejectSource(mount.RootDirectory);
            result.Warnings.AddRange(mount.MountWarnings);

            var chrBytes = mount.ReadFileBytes($"/chr/{srcChr}.chrbnd.dcx");
            if (chrBytes == null || chrBytes.Length == 0)
            {
                result.Error = $"Could not find /chr/{srcChr}.chrbnd.dcx in '{request.SourceDirectory}'.";
                return result;
            }

            // 1. Convert chrbnd.dcx FLVER2s in memory first (id=300 ER physics HKX is synthesized after upgrading skeleton.hkx)
            var materialBank = erProject.Handler?.MaterialData?.PrimaryBank;
            var sourceMaterialLookup = ERCrossGameFlverMaterialConverter.CreateSourceMaterialLookup(mount, request.SourceGame, result.Warnings);
            var embeddedTpfs = ERCrossGameFlverMaterialConverter.ExtractAndNormalizeTpfsFromBinder(chrBytes, out _);
            var flverMaterialMasks = new HashSet<int>();
            var referencedTextureStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using var erChrBnd = new BND4
            {
                Version = ERWorldCreatorConstants.ErBinderVersion,
                Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                Unicode = true,
                Extended = 4,
                Compression = ERWorldCreatorConstants.ErDcxType
            };

            FLVER2 primaryConvertedFlver = null;
            using (var srcChrBnd = BND4.Read(chrBytes))
            {
                var usedChrLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in srcChrBnd.Files)
                {
                    if (f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase))
                    {
                        var flver = FLVER2.Read(f.Bytes.ToArray());
                        ERCrossGameFlverMaterialConverter.ConvertFlverToEldenRing(flver, request.SourceGame, isSkinnedCharacter: true, out var fNotes);
                        ERCrossGameFlverMaterialConverter.RemapMaterialsToEldenRing(
                            flver,
                            request.SourceGame,
                            isCharacter: true,
                            materialBank,
                            fNotes,
                            sourceMaterialLookup);
                        result.Notes.AddRange(fNotes);

                        primaryConvertedFlver ??= flver;

                        foreach (var mask in ERCrossGameFlverMaterialConverter.ExtractMaterialModelMasks(flver))
                            flverMaterialMasks.Add(mask);

                        foreach (var mat in flver.Materials)
                        {
                            foreach (var tex in mat.Textures)
                            {
                                var stem = Path.GetFileNameWithoutExtension((tex.Path ?? "").Replace('\\', '/'));
                                if (!string.IsNullOrWhiteSpace(stem)
                                    && !stem.StartsWith("SYSTEX_", StringComparison.OrdinalIgnoreCase)
                                    && !stem.Contains("dummy", StringComparison.OrdinalIgnoreCase))
                                {
                                    referencedTextureStems.Add(stem);
                                }
                            }
                        }

                        var leaf = MapLeafNameForTarget(f.Name, srcChr, dstChr, $"{dstChr}.flver", usedChrLeaves);
                        erChrBnd.Files.Add(new BinderFile(
                            Binder.FileFlags.Flag1,
                            f.ID,
                            $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\{leaf}",
                            flver.Write(DCX.Type.None))
                        { CompressionType = DCX.Type.None });
                    }
                    else if (f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Notes.Add($"Replaced incompatible source physics HKX '{Path.GetFileName(f.Name.Replace('\\', '/'))}' with synthesized ER Havok 2018 physics/ragdoll HKX.");
                    }
                }
            }

            token.ThrowIfCancellationRequested();
            if (primaryConvertedFlver == null || !primaryConvertedFlver.Meshes.Any(m => m.Vertices.Count > 0))
                throw new InvalidDataException($"{srcChr}.chrbnd.dcx has no renderable FLVER2 mesh.");
            var bodyMetrics = ERCharacterPhysicsBuilder.ComputeCharacterBodyMetrics(primaryConvertedFlver);

            // 2. Collect local and shared textures before packing the two ER detail levels.
            var (hiTpfs, loTpfs) = ResolveCharacterTextures(
                mount, srcChr, embeddedTpfs, referencedTextureStems, result, token);

            if (hiTpfs.Count > 0 || loTpfs.Count > 0)
            {
                var packedHi = ERCrossGameFlverMaterialConverter.PackErChrTexBnd(dstChr, hiTpfs.Concat(loTpfs).ToList(), "h", result.Warnings);
                var packedLo = ERCrossGameFlverMaterialConverter.PackErChrTexBnd(dstChr, loTpfs.Concat(hiTpfs).ToList(), "l", result.Warnings);
                foreach (var packed in new[] { packedHi, packedLo })
                {
                    using var binder = BND4.Read(packed);
                    var textures = TPF.Read(binder.Files.Single().Bytes.ToArray()).Textures;
                    foreach (var name in referencedTextureStems)
                    {
                        string expected = packed == packedLo ? name + "_l" : name;
                        if (!textures.Any(t => string.Equals(t.Name, expected, StringComparison.OrdinalIgnoreCase)))
                            result.Warnings.Add($"Missing texture {expected} in {binder.Files[0].Name}.");
                    }
                }
                var texHighVfs = $"/chr/{dstChr}_h.texbnd.dcx";
                var texLowVfs = $"/chr/{dstChr}_l.texbnd.dcx";
                batch.Add(texHighVfs, packedHi);
                batch.Add(texLowVfs, packedLo);
                result.TexBndVfsPath = texHighVfs;
                result.Notes.Add($"Packed {hiTpfs.Sum(t => t.Tpf.Textures.Count)} hi / {loTpfs.Sum(t => t.Tpf.Textures.Count)} lo texture(s) -> {texHighVfs} & {texLowVfs}.");
            }

            else if (referencedTextureStems.Count != 0)
                result.Warnings.Add($"No TPFs for referenced textures: {string.Join(", ", referencedTextureStems)}.");

            token.ThrowIfCancellationRequested();
            // 3. Port anibnd.dcx (ER compendium + skeleton/anims hk2018 + TAE EventBank 36)
            if (srcChr.Length == 5 && srcChr[0] == 'c' && char.IsDigit(srcChr[4]) && srcChr[4] != '0')
            {
                var baseChr = srcChr[..4] + "0";
                if (mount.FileExists($"/chr/{baseChr}.anibnd.dcx"))
                {
                    result.Warnings.Add($"Source character '{srcChr}' also has a base archive /chr/{baseChr}.anibnd.dcx; animations/VFX may depend on {baseChr}.");
                }
            }

            Havok.hk2018.hkaSkeleton targetSkeleton = null;
            byte[] upgradedSkeletonBytes = null;
            HavokCompendium erAniCompendium = null;
            var availableAttackAnimIds = new List<int>();
            var taeAttackJudgeIds = new HashSet<int>();

            if (request.UpgradeHavokSkeletonAndAnims)
            {
                // Use the same sibling discovery and base-first ordering as the animation viewer.
                var paths = AnimationPackage.FindCharacterBinders(mount.VFS, $"/chr/{srcChr}.chrbnd.dcx", srcChr).ToArray();
                if (paths.Length == 0)
                    throw new InvalidDataException($"Missing /chr/{srcChr}.anibnd.dcx. Include the character's animation binder or disable animation upgrade for a model-only import.");
                var sourceAniFiles = new List<BinderFile>();
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        // Read from managed memory, so entries remain valid after the binder is disposed.
                        using var binder = BND4.Read(mount.VFS.ReadFileOrThrow(path));
                        sourceAniFiles.AddRange(binder.Files);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidDataException($"Cannot open animation binder '{path}'. {ex.Message}", ex);
                    }
                }
                if (paths.Length > 1)
                    result.Notes.Add($"Combined {paths.Length} animation binders for {srcChr}.");

                using var erAniBnd = new BND4
                {
                    Version = ERWorldCreatorConstants.ErBinderVersion,
                    Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                    Unicode = true,
                    Extended = 4,
                    Compression = ERWorldCreatorConstants.ErDcxType
                };

                var sourceCompendia = new Dictionary<ulong, HavokCompendium>();
                foreach (var compFile in sourceAniFiles.Where(f => f.ID == 7000000 || f.Name.EndsWith(".compendium", StringComparison.OrdinalIgnoreCase)))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var raw = compFile.Bytes.ToArray();
                        if (DCX.Is(raw)) raw = DCX.Decompress(raw).ToArray();
                        var comp = HavokFile.ReadCompendium(raw, SourceHavokProfile(request.SourceGame));
                        foreach (var id in comp.Ids)
                            if (!sourceCompendia.TryAdd(id, comp) &&
                                !sourceCompendia[id].TypeSectionBytes.AsSpan().SequenceEqual(comp.TypeSectionBytes))
                                throw new InvalidDataException($"Conflicting type tables for compendium ID {id}. Use matching source animation binders.");
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidDataException($"Cannot load source compendium '{compFile.Name}'. {ex.Message}", ex);
                    }
                }

                bool hasErCompendium = TryLoadVanillaErAnimCompendium(erProject, out var erCompBytes, out var erCompendium);
                erAniCompendium = erCompendium;
                if (hasErCompendium)
                {
                    erAniBnd.Files.Add(new BinderFile(
                        Binder.FileFlags.Flag1,
                        7000000,
                        $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\hkx_compendium\{dstChr}.compendium",
                        erCompBytes)
                    { CompressionType = DCX.Type.None });
                }

                if (!hasErCompendium)
                    result.Notes.Add("No usable ER animation compendium found. Included inline HKX type tables.");
                if (sourceAniFiles.Count(IsSkeletonHkxEntry) != 1)
                    throw new InvalidDataException($"Expected exactly one skeleton.hkx across {srcChr} animation binders. Check the base character archive.");

                string hkxFolder = hasErCompendium ? "hkx_compendium" : "hkx";
                var hkxAnimIds = new HashSet<int>();
                var attacks = new HashSet<(int Animation, int Clip)>();
                int taeCount = sourceAniFiles.Count(f => f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase));
                if (!request.RemapTae && taeCount > 0)
                    result.Warnings.Add($"Skipped {taeCount} source TAE files because remapping is disabled.");
                if (request.RemapTae && taeCount == 0)
                    result.Warnings.Add("No TAE files found. No animation events or attack references were imported.");
                var usedAniLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool hasIdle000000 = false;
                byte[] idle20Bytes = null;
                byte[] firstAnimBytes = null;

                // Resolve the rig before any clip, regardless of source binder order.
                foreach (var f in sourceAniFiles.OrderByDescending(IsSkeletonHkxEntry))
                {
                    token.ThrowIfCancellationRequested();
                    if (f.ID == 7000000 || f.Name.EndsWith(".compendium", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            bool isSkeleton = IsSkeletonHkxEntry(f);
                            var raw = f.Bytes.ToArray();
                            if (DCX.Is(raw)) raw = DCX.Decompress(raw).ToArray();
                            sourceCompendia.TryGetValue(HavokFile.Sniff(raw).CompendiumRef, out var aniCompendium);
                            var upgradedAnim = TryUpgradeHavokAnimationToEr2018(
                                raw,
                                request.SourceGame,
                                aniCompendium,
                                erCompendium,
                                overrideSkeletonName: dstChr,
                                targetSkeleton: targetSkeleton,
                                reportLoss: message => result.Warnings.Add($"{Path.GetFileName(f.Name)}: {message}"));
                            if (upgradedAnim == null)
                            {
                                if (isSkeleton)
                                    throw new InvalidDataException("Expected a skeleton in an hkaAnimationContainer.");
                                result.Warnings.Add($"Skipped non-animation HKX '{Path.GetFileName(f.Name.Replace('\\', '/'))}' in anibnd.");
                                continue;
                            }

                            var output = HavokFile.Read(upgradedAnim, HavokProfile.ER, erCompendium);
                            if (isSkeleton)
                            {
                                var skeletons = output.ObjectsOf<Havok.hk2018.hkaSkeleton>().ToList();
                                if (skeletons.Count != 1 || skeletons[0].m_name != dstChr)
                                    throw new InvalidDataException($"Expected one ER skeleton named '{dstChr}'.");
                                targetSkeleton = skeletons[0];
                                result.UpgradedSkeletonFiles++;
                                upgradedSkeletonBytes = upgradedAnim;
                            }
                            else
                            {
                                var bindings = output.ObjectsOf<Havok.hk2018.hkaAnimationBinding>().ToList();
                                if (bindings.Count == 0 || bindings.Any(b => b.m_animation == null || b.m_originalSkeletonName != dstChr))
                                    throw new InvalidDataException($"Expected a bound clip for '{dstChr}'. Check the animation entry and skeleton.");
                                result.UpgradedAnimationFiles++;
                            }

                            int outId = 1_000_000;
                            if (!isSkeleton)
                            {
                                // AnimationPackage only indexes ER clips at >= 1e9 and resolves IDs modulo 1e9.
                                if (f.ID < 0)
                                    throw new InvalidDataException("Missing animation ID. Supply an indexed animation binder.");
                                int relativeAnimId = f.ID % 1_000_000_000;
                                outId = 1_000_000_000 + relativeAnimId;
                                if (!hkxAnimIds.Add(relativeAnimId))
                                    throw new InvalidDataException($"Duplicate ER animation ID {outId}. Check the source animation binders for conflicting clips.");
                                if (outId == 1000000000)
                                    hasIdle000000 = true;
                                else if (outId == 1000000020)
                                    idle20Bytes = upgradedAnim;

                                firstAnimBytes ??= upgradedAnim;
                            }

                            var leaf = isSkeleton
                                ? "skeleton.hkx"
                                : MapLeafNameForTarget(f.Name, srcChr, dstChr, $"{dstChr}_{f.ID}.hkx", usedAniLeaves);
                            if (isSkeleton)
                                usedAniLeaves.Add(leaf);
                            erAniBnd.Files.Add(new BinderFile(
                                Binder.FileFlags.Flag1,
                                outId,
                                $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\{hkxFolder}\{leaf}",
                                upgradedAnim)
                            { CompressionType = DCX.Type.None });
                        }
                        catch (Exception ex)
                        {
                            throw new InvalidDataException($"Failed to convert '{Path.GetFileName(f.Name)}'. {ex.Message}", ex);
                        }
                    }
                    else if (request.RemapTae && f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase))
                    {
                        erAniBnd.Files.Add(PortTaeEntry(f, srcChr, dstChr, taeCount > 1, request, result,
                            usedAniLeaves, attacks, taeAttackJudgeIds));
                    }
                }

                foreach (var (animation, clip) in attacks)
                {
                    if (hkxAnimIds.Contains(clip))
                        availableAttackAnimIds.Add(animation);
                    else
                        result.Warnings.Add($"Excluded TAE attack {animation} from AI because HKX clip {clip} is missing.");
                }

                if (firstAnimBytes == null)
                    throw new InvalidDataException($"No usable animation clips in {srcChr}.anibnd.dcx. Include a bound skeleton and animations, or disable animation upgrade for a model-only import.");
                var fallbackIdle = idle20Bytes ?? firstAnimBytes;
                if (!hasIdle000000 && fallbackIdle != null)
                {
                    erAniBnd.Files.Add(new BinderFile(
                        Binder.FileFlags.Flag1,
                        1000000000,
                        $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\{hkxFolder}\a000_000000.hkx",
                        fallbackIdle)
                    { CompressionType = DCX.Type.None });
                    result.UpgradedAnimationFiles++;
                    result.Notes.Add($"Synthesized default ER idle clip a000_000000.hkx (ID 1000000000) from idle fallback.");
                }

                var duplicate = erAniBnd.Files.GroupBy(f => f.ID).FirstOrDefault(g => g.Count() > 1);
                if (duplicate != null)
                    throw new InvalidDataException($"Duplicate anibnd ID {duplicate.Key}. Check source animation and TAE entries.");
                erAniBnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
                var aniVfs = $"/chr/{dstChr}.anibnd.dcx";
                batch.Add(aniVfs, erAniBnd.Write());
                result.AniBndVfsPath = aniVfs;
            }
            else
            {
                result.Warnings.Add("Animation upgrade disabled. No animation or TAE binder generated. Physics uses FLVER nodes.");
            }

            // Synthesize standalone ER Havok 2018 physics/ragdoll HKX (id=300 {dstChr}.hkx) for hit detection & character collision
            if (primaryConvertedFlver != null)
            {
                var physicsHkx = ERCharacterPhysicsBuilder.BuildErCharacterPhysicsHkx(upgradedSkeletonBytes, erAniCompendium, primaryConvertedFlver);
                erChrBnd.Files.Add(new BinderFile(
                    Binder.FileFlags.Flag1,
                    300,
                    $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\{dstChr}.hkx",
                    physicsHkx)
                { CompressionType = DCX.Type.None });
                result.Notes.Add($"Synthesized ER Havok 2018 character physics/ragdoll HKX (id=300 {dstChr}.hkx).");
            }

            erChrBnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
            var chrVfs = $"/chr/{dstChr}.chrbnd.dcx";
            batch.Add(chrVfs, erChrBnd.Write());
            result.ChrBndVfsPath = chrVfs;

            // 3b. Port / generate clean retargeted ER .behbnd.dcx + dedicated /action/script/{dstChr}.hks matching dstChr
            if (request.UpgradeHavokSkeletonAndAnims && TryLoadVanillaErBehBnd(erProject, request.ParamTemplate, out var tmplBehChr, out var tmplBehBytes))
            {
                try
                {
                    bool wroteDedicatedHks = false;
                    var sourceHksFs = erProject?.VFS?.VanillaFS ?? erProject?.VFS?.FS;
                    var tmplHksVfs = $"/action/script/{tmplBehChr}.hks";
                    if (sourceHksFs != null && sourceHksFs.FileExists(tmplHksVfs))
                    {
                        var hksData = sourceHksFs.ReadFile(tmplHksVfs);
                        if (hksData != null && hksData.Value.Length > 0)
                        {
                            var dstHksVfs = $"/action/script/{dstChr}.hks";
                            batch.Add(dstHksVfs, hksData.Value.ToArray());
                            result.HksVfsPath = dstHksVfs;
                            wroteDedicatedHks = true;
                            result.Notes.Add($"Created dedicated action script {dstHksVfs} from {tmplBehChr}.hks.");
                        }
                    }

                    var retargetedBeh = BuildRetargetedErBehBnd(tmplBehBytes, tmplBehChr, dstChr, wroteDedicatedHks);
                    var behVfs = $"/chr/{dstChr}.behbnd.dcx";
                    batch.Add(behVfs, retargetedBeh);
                    result.BehBndVfsPath = behVfs;
                    result.Notes.Add($"Generated sanitized ER behavior graph ({tmplBehChr} -> {dstChr}) -> {behVfs}.");
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException($"Failed to generate {dstChr}.behbnd.dcx from {tmplBehChr}: {ex.Message}", ex);
                }
            }
            else
            {
                if (request.ScaffoldParams)
                    throw new InvalidDataException("Missing vanilla ER behavior template (.behbnd.dcx). Check the mounted game folder.");
                result.Warnings.Add($"No vanilla ER .behbnd.dcx available in project VFS; /chr/{dstChr}.behbnd.dcx was not generated.");
            }

            token.ThrowIfCancellationRequested();
            if (request.ScaffoldParams && availableAttackAnimIds.Count == 0)
                throw new InvalidDataException("No usable melee attack. Supply an animation binder with a matching 3000–3030 HKX clip and TAE type 1 event, or disable gameplay export.");
            var outputs = new[] { chrVfs, result.AniBndVfsPath, result.BehBndVfsPath, result.HksVfsPath,
                result.TexBndVfsPath, string.IsNullOrEmpty(result.TexBndVfsPath) ? "" : $"/chr/{dstChr}_l.texbnd.dcx",
                request.AttachAiScript ? $"/script/{battleGoalId:D6}_battle.luabnd.dcx" : "" };
            var entry = new ERPortedEnemy(dstChr, request.TargetNpcParamId, request.TargetThinkParamId,
                battleGoalId, taeAttackJudgeIds.Order().ToArray(), request.ScaffoldParams,
                outputs.Where(p => !string.IsNullOrEmpty(p)).ToArray());
            var commit = entry.StageParams(erProject, batch, request, result, bodyMetrics, flverMaterialMasks,
                primaryConvertedFlver.Dummies.Select(d => d.ReferenceID).Where(id => id >= 0).Distinct().Order().ToArray(), prior);

            // 5. Attach ER Lua 5.0 AI battle goal binder (/script/{battleGoalId:D6}_battle.luabnd.dcx)
            if (request.AttachAiScript)
            {
                var luaVfs = $"/script/{battleGoalId:D6}_battle.luabnd.dcx";
                var goalSource = ERLuaScriptService.BuildErBattleGoalScript(
                    battleGoalId,
                    $"{dstChr}_Battle",
                    availableAttackAnimIds,
                    bodyMetrics.MeleeAttackRange);
                if (availableAttackAnimIds.Count == 0)
                    result.Warnings.Add("No matching melee TAE and HKX. Exported a movement-only goal.");
                if (request.PortSourceLuaIfPresent && mount.FileExists($"/script/{srcChr}.luabnd.dcx"))
                    result.Warnings.Add("Source Lua cannot be registered unchanged. Generated the ER Lua 5.0 goal instead.");
                var packed = ERLuaScriptService.BuildErBattleLuaBnd(battleGoalId, goalSource);
                using var lua = BND4.Read(packed);
                var reopenedScript = System.Text.Encoding.UTF8.GetString(lua.Files.Single(f => f.ID == 1000).Bytes.Span);
                if (reopenedScript != goalSource || ERLuaScriptService.ValidateLuaSyntax(reopenedScript).Any(d => d.Severity == "Error")
                    || !LUAGNL.Read(lua.Files.Single(f => f.ID == 1000000).Bytes.ToArray()).LongFormat)
                    throw new InvalidDataException($"Generated goal {battleGoalId} failed ER Lua validation.");
                batch.Add(luaVfs, packed);
                result.LuaBndVfsPath = luaVfs;
                result.Notes.Add($"Generated ER Lua 5.0 AI battle goal -> {luaVfs} (goalId={battleGoalId}, logicId=10000).");
            }

            void Finish()
            {
                token.ThrowIfCancellationRequested();
                if (request.SpawnInActiveMap && activeMapView.Selection.SelectedMapContainer != activeMap)
                    throw new InvalidOperationException("The selected map changed during conversion. Select the intended map and retry.");
                bool repair = request.SpawnInActiveMap && prior != null &&
                    ERPortPlacement.Existing(activeMap, dstChr).Count != 0;
                var ground = request.SpawnInActiveMap && !repair
                    ? EREnemyGround.Find(activeMapView, activeMap, request.SpawnPosition, worldSpace: true) : null;
                commit();
                result.TargetChrId = dstChr;
                result.TargetNpcParamId = request.TargetNpcParamId;
                result.TargetThinkParamId = request.TargetThinkParamId;
                result.TargetBattleGoalId = battleGoalId;
                result.TargetBehaviorVariationId = chrNum * 10;
                result.Success = true;
                result.Summary = $"Saved {srcChr} -> {dstChr} | Skeletons={result.UpgradedSkeletonFiles} | Animations={result.UpgradedAnimationFiles} | Params={result.UpdatedParams.Count}";
                try
                {
                    ERCustomShapeBuilder.RegisterAssetLocatorEntry(erProject.Locator.ChrFiles, chrVfs, dstChr, "chrbnd");
                    InvalidateAndRefreshCharacterVisuals(erProject, dstChr, activeMapView, activeMap);
                    if (repair)
                        result.Summary += " | " + ERPortPlacement.Repair(activeMapView, activeMap, dstChr);
                    else if (request.SpawnInActiveMap)
                    {
                        var spawn = EREnemyImporterService.PlaceEnemyInMap(activeMapView, activeMap, new EREnemyPlacementRequest
                        {
                            ChrId = dstChr, NpcParamId = entry.NpcId, ThinkParamId = entry.ThinkId,
                            TalkId = -1, Position = request.SpawnPosition, Ground = ground, PullDependencies = false
                        });
                        if (!spawn.Success)
                            throw new InvalidOperationException(spawn.Error);
                        result.Summary += " | " + spawn.Summary;
                    }
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.Error = $"Saved {dstChr} files, but editor refresh or placement failed. {ex.Message}";
                }
            }
            if (publish == null) Finish();
            else publish(Finish);
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"Character port failed: {ex.Message}";
            if (Smithbox.Instance != null)
                Smithbox.LogError(typeof(ERCrossGameCharacterPortService), result.Error, ex);
            return result;
        }
    }

    public static byte[] BuildRetargetedErBehBnd(byte[] templateBehBndBytes, string templateChrId, string dstChrId, bool useDedicatedDstHks = false)
    {
        if (templateBehBndBytes == null || templateBehBndBytes.Length == 0)
            throw new ArgumentException("Template behbnd bytes cannot be empty.", nameof(templateBehBndBytes));

        var srcChr = NormalizeChrId(templateChrId);
        var dstChr = NormalizeChrId(dstChrId);
        using var srcBeh = BND4.Read(templateBehBndBytes);

        var dstBeh = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        foreach (var f in srcBeh.Files)
        {
            byte[] outBytes = f.Bytes.ToArray();
            string outName = f.Name ?? "";

            if (f.ID == 7000300)
            {
                var doc = HavokFile.Read(outBytes, HavokProfile.ER);
                if (doc.Root is Havok.hk2018.hkRootLevelContainer root)
                {
                    foreach (var v in root.m_namedVariants)
                    {
                        if (v.m_variant is Havok.hk2018.hkbProjectData pd && pd.m_stringData != null)
                        {
                            pd.m_stringData.m_behaviorFilenames = [$@"Behaviors\{dstChr}.hkt", @"Behaviors\c9997.hkt"];
                            pd.m_stringData.m_characterFilenames = [$@"Characters\{dstChr}.hkt"];
                            pd.m_stringData.m_fullPathToSource = $@"N:\GR\data\INTERROOT_win64\action\{dstChr}\{dstChr}.hkp";
                        }
                    }
                    outBytes = HavokFile.Write(doc);
                }
                outName = $@"N:\GR\data\INTERROOT_win64\action\{dstChr}\Export\{dstChr}.hkx";
            }
            else if (f.ID == 7000400)
            {
                var doc = HavokFile.Read(outBytes, HavokProfile.ER);
                if (doc.Root is Havok.hk2018.hkRootLevelContainer root)
                {
                    foreach (var v in root.m_namedVariants)
                    {
                        if (v.m_variant is Havok.hk2018.hkbCharacterData cd)
                        {
                            SanitizeErCharacterData(cd, srcChr, dstChr, useDedicatedDstHks);
                        }
                    }
                    outBytes = HavokFile.Write(doc);
                }
                outName = $@"N:\GR\data\INTERROOT_win64\action\{dstChr}\Export\Characters\{dstChr}.hkx";
            }
            else if (f.ID == 7000500)
            {
                var doc = HavokFile.Read(outBytes, HavokProfile.ER);
                if (doc.Root is Havok.hk2018.hkRootLevelContainer root)
                {
                    foreach (var v in root.m_namedVariants)
                    {
                        if (v.m_variant is Havok.hk2018.hkbBehaviorGraph bg)
                        {
                            bg.m_name = $"{dstChr}.hkb";
                        }
                    }
                    outBytes = HavokFile.Write(doc);
                }
                outName = $@"N:\GR\data\INTERROOT_win64\action\{dstChr}\Export\Behaviors\{dstChr}.hkx";
            }
            else if (f.ID == 7000501)
            {
                outName = $@"N:\GR\data\INTERROOT_win64\action\{dstChr}\Export\Behaviors\c9997.hkx";
            }
            else if (!string.IsNullOrEmpty(srcChr))
            {
                outName = outName.Replace(srcChr, dstChr, StringComparison.OrdinalIgnoreCase);
            }

            dstBeh.Files.Add(new BinderFile(
                Binder.FileFlags.Flag1,
                f.ID,
                outName,
                outBytes)
            {
                CompressionType = f.CompressionType
            });
        }

        dstBeh.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
        return dstBeh.Write();
    }

    private static void SanitizeErCharacterData(Havok.hk2018.hkbCharacterData cd, string templateChr, string dstChr, bool useDedicatedDstHks = false)
    {
        if (cd.m_stringData != null)
        {
            cd.m_stringData.m_name = dstChr;
            cd.m_stringData.m_rigName = $@"..\..\..\..\Model\chr\{dstChr}\hkt\skeleton.hkt";
            cd.m_stringData.m_ragdollName = null;
            cd.m_stringData.m_behaviorFilename = $@"Behaviors\{dstChr}.hkt";

            var fallbackHks = useDedicatedDstHks
                ? $"{dstChr}.hks"
                : (string.IsNullOrEmpty(templateChr) ? "c3010.hks" : $"{templateChr}.hks");

            if (useDedicatedDstHks)
            {
                cd.m_stringData.m_luaFiles = ["c9997.hks", "modifier.hks", fallbackHks];
            }
            else if (cd.m_stringData.m_luaFiles == null || cd.m_stringData.m_luaFiles.Count == 0)
            {
                cd.m_stringData.m_luaFiles = ["c9997.hks", "modifier.hks", fallbackHks];
            }
        }

        if (cd.m_numBonesPerLod != null)
            cd.m_numBonesPerLod.Clear();

        if (cd.m_boneAttachmentBoneIndices != null)
            cd.m_boneAttachmentBoneIndices.Clear();

        if (cd.m_boneAttachmentTransforms != null)
            cd.m_boneAttachmentTransforms.Clear();

        if (cd.m_propertySheets != null)
        {
            cd.m_propertySheets.RemoveAll(ps => ps is Havok.hk2018.hkbFootIkDriverInfo or Havok.hk2018.hkbHandIkDriverInfo);
            foreach (var ps in cd.m_propertySheets)
            {
                if (ps is Havok.hk2018.hkbMirroredSkeletonInfo mirrored)
                {
                    mirrored.m_bonePairMap?.Clear();
                    mirrored.m_partitionPairMap?.Clear();
                }
            }
        }

        if (cd.m_characterPropertyValues != null)
        {
            var names = cd.m_stringData?.m_characterPropertyNames;
            var wordVals = cd.m_characterPropertyValues.m_wordVariableValues;
            if (names != null && wordVals != null)
            {
                int count = Math.Min(names.Count, wordVals.Count);
                for (int i = 0; i < count; i++)
                {
                    var propName = names[i] ?? "";
                    if (propName.StartsWith("RefTwistNeckStart", StringComparison.OrdinalIgnoreCase)
                        || propName.StartsWith("RefTwistNeckEnd", StringComparison.OrdinalIgnoreCase)
                        || propName.StartsWith("RefTwistSpineStart", StringComparison.OrdinalIgnoreCase)
                        || propName.StartsWith("RefTwistSpineEnd", StringComparison.OrdinalIgnoreCase)
                        || propName.Equals("CultRagdollBoneIndex", StringComparison.OrdinalIgnoreCase)
                        || propName.Equals("RefQuadrupedTwistRoot", StringComparison.OrdinalIgnoreCase))
                    {
                        wordVals[i].m_value = -1;
                    }
                    else if (propName.Equals("RefTwistEnable", StringComparison.OrdinalIgnoreCase)
                        || propName.Equals("RefQuadrupedTwistEnable", StringComparison.OrdinalIgnoreCase))
                    {
                        wordVals[i].m_value = 0;
                    }
                }
            }

            if (cd.m_characterPropertyValues.m_variantVariableValues != null)
            {
                foreach (var variant in cd.m_characterPropertyValues.m_variantVariableValues)
                {
                    if (variant is Havok.hk2018.hkbBoneWeightArray bwa)
                        bwa.m_boneWeights?.Clear();
                }
            }
        }
    }

    private static bool TryLoadVanillaErAnimCompendium(ProjectEntry erProject, out byte[] rawCompendiumBytes, out HavokCompendium compendium)
    {
        rawCompendiumBytes = null;
        compendium = null;
        var fs = erProject?.VFS?.VanillaFS ?? erProject?.VFS?.FS;
        if (fs == null)
            return false;

        foreach (var candidate in new[] { "/chr/c4711.anibnd.dcx", "/chr/c0100.anibnd.dcx", "/chr/c3010_div00.anibnd.dcx" })
        {
            try
            {
                if (!fs.FileExists(candidate))
                    continue;
                var aniBytes = fs.ReadFile(candidate);
                if (aniBytes == null || aniBytes.Value.Length == 0)
                    continue;

                using var bnd = BND4.Read(aniBytes.Value.ToArray());
                var compFile = bnd.Files.FirstOrDefault(f => f.ID == 7000000 || f.Name.EndsWith(".compendium", StringComparison.OrdinalIgnoreCase));
                if (compFile == null)
                    continue;

                var bytes = compFile.Bytes.ToArray();
                compendium = HavokFile.ReadCompendium(bytes, HavokProfile.ER);
                rawCompendiumBytes = bytes;
                return true;
            }
            catch
            {
                // Try next compendium source
            }
        }

        return false;
    }

    private static bool TryLoadVanillaErBehBnd(
        ProjectEntry erProject,
        ERCharacterParamTemplate template,
        out string templateChrId,
        out byte[] behBytes)
    {
        templateChrId = null;
        behBytes = null;
        var fs = erProject?.VFS?.VanillaFS ?? erProject?.VFS?.FS;
        if (fs == null)
            return false;

        var candidates = new List<string>();
        if (template != null && template.TemplateNpcParamId > 0)
        {
            int chrNum = template.TemplateNpcParamId / 10000;
            if (chrNum > 0)
                candidates.Add($"c{chrNum:D4}");
        }
        candidates.AddRange(["c3010", "c4711", "c2010", "c0100"]);

        foreach (var chr in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var vfs = $"/chr/{chr}.behbnd.dcx";
            try
            {
                if (!fs.FileExists(vfs))
                    continue;
                var data = fs.ReadFile(vfs);
                if (data != null && data.Value.Length > 0)
                {
                    templateChrId = chr;
                    behBytes = data.Value.ToArray();
                    return true;
                }
            }
            catch
            {
                // Try next behbnd template
            }
        }

        return false;
    }

    private static bool IsSkeletonHkxEntry(BinderFile f)
    {
        if (f == null || !f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase))
            return false;
        if (f.ID is 1000000 or 4000000)
            return true;
        var leaf = Path.GetFileName((f.Name ?? "").Replace('\\', '/'));
        return leaf.Equals("skeleton.hkx", StringComparison.OrdinalIgnoreCase);
    }

    private static void AccumulateTaeStats(ERTaeRemapStats total, ERTaeRemapStats add)
    {
        if (total == null || add == null)
            return;
        total.AnimationCount += add.AnimationCount;
        total.KeptEventCount += add.KeptEventCount;
        total.StrippedEventCount += add.StrippedEventCount;
        total.RemappedSoundCount += add.RemappedSoundCount;
        total.RemappedVfxCount += add.RemappedVfxCount;
        total.Warnings.UnionWith(add.Warnings);
        foreach (var t in add.StrippedEventTypes)
            total.StrippedEventTypes.Add(t);
    }

    private static string MapLeafNameForTarget(
        string binderEntryPath,
        string srcChr,
        string dstChr,
        string fallbackLeaf,
        HashSet<string> usedLeaves)
    {
        var leaf = Path.GetFileName((binderEntryPath ?? "").Replace('\\', '/'));
        if (string.IsNullOrEmpty(leaf))
            leaf = fallbackLeaf;

        if (!string.IsNullOrEmpty(srcChr) && leaf.Contains(srcChr, StringComparison.OrdinalIgnoreCase))
            leaf = leaf.Replace(srcChr, dstChr, StringComparison.OrdinalIgnoreCase);

        if (usedLeaves.Add(leaf))
            return leaf;

        var ext = Path.GetExtension(leaf);
        var stem = Path.GetFileNameWithoutExtension(leaf);
        int idx = 1;
        string candidate;
        do
        {
            candidate = $"{stem}_{idx++}{ext}";
        } while (!usedLeaves.Add(candidate));

        return candidate;
    }

    private static void InvalidateAndRefreshCharacterVisuals(
        ProjectEntry erProject,
        string dstChr,
        MapEditorView activeMapView,
        MapContainer activeMap)
    {
        if (Smithbox.Instance?.HasRenderer != true || erProject == null || string.IsNullOrWhiteSpace(dstChr))
            return;

        try
        {
            ResourceManager.DefaultPool.UnloadContainer($"chr/{dstChr}.chrbnd.dcx");
            ResourceManager.DefaultPool.UnloadContainer($"chr/{dstChr}_h.texbnd.dcx");
            ResourceManager.DefaultPool.UnloadContainer($"chr/{dstChr}_l.texbnd.dcx");
            ResourceManager.DefaultPool.UnloadContainer($"chr/{dstChr}.texbnd.dcx");

            if (ResourceManager.DefaultPool.TryFind<FlverResource>(dstChr, out var flverHandle) && flverHandle != null)
            {
                MeshProviderCache.InvalidateMeshProvider(flverHandle);
            }

            var seenMaps = new HashSet<MapContainer>();
            var maps = erProject.Handler?.MapData?.PrimaryBank?.Maps;
            if (maps != null)
            {
                foreach (var wrapper in maps.Values)
                {
                    if (wrapper?.MapContainer != null)
                        seenMaps.Add(wrapper.MapContainer);
                }
            }
            if (activeMap != null)
                seenMaps.Add(activeMap);

            foreach (var map in seenMaps)
            {
                foreach (var ent in map.Objects.OfType<MsbEntity>())
                {
                    var model = ent.GetPartModelName() ?? ent.ModelName;
                    if (string.Equals(model, dstChr, StringComparison.OrdinalIgnoreCase))
                    {
                        ent.RefreshModel();
                    }
                }
            }

            activeMapView?.Universe?.ScheduleTextureRefresh();
        }
        catch (Exception ex)
        {
            Smithbox.LogError(typeof(ERCrossGameCharacterPortService), $"Viewport refresh warning for '{dstChr}': {ex.Message}", ex);
        }
    }

    internal static string NormalizeChrId(string chrId)
    {
        var trimmed = (chrId ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(trimmed))
            return "";
        var digits = trimmed.StartsWith('c') ? trimmed[1..] : trimmed;
        return digits.Length == 4 && digits != "0000" && digits.All(char.IsAsciiDigit) ? "c" + digits : "";
    }

    internal static Param.Row GetOrCreateClonedRow(Param param, int rowId, string name, int templateId)
    {
        var existing = param.Rows.FirstOrDefault(r => r.ID == rowId);
        if (existing != null)
        {
            if (!string.IsNullOrWhiteSpace(name))
                existing.Name = name;
            return existing;
        }

        var template = param.Rows.FirstOrDefault(r => r.ID == templateId) ?? param.Rows.FirstOrDefault();
        Param.Row created = template != null
            ? new Param.Row(template) { ID = rowId, Name = name }
            : new Param.Row(rowId, name, param);

        param.AddRow(created);
        return created;
    }

    internal static void SetCellIfExists(Param.Row row, string fieldName, object value)
    {
        var cell = row[fieldName];
        if (cell == null)
        {
            foreach (var c in row.Cells)
            {
                if (string.Equals(c.Def.InternalName, fieldName, StringComparison.OrdinalIgnoreCase))
                {
                    cell = c;
                    break;
                }
            }
        }
        if (cell == null)
            return;

        var cellValue = cell.Value;
        var current = cellValue.Value;
        if (current != null)
        {
            var targetType = current.GetType();
            if (value != null && value.GetType() != targetType)
                value = Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
        }

        cellValue.SetValue(value);
    }

    private static void EnsureNonZeroCell(Param.Row row, string fieldName, object fallbackValue)
    {
        var cell = row[fieldName];
        if (!cell.HasValue)
            return;

        var val = cell.Value.Value;
        if (val != null && Convert.ToInt64(val, CultureInfo.InvariantCulture) == 0)
            SetCellIfExists(row, fieldName, fallbackValue);
    }
}
