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
    public int FallbackSoundId { get; set; } = 1000000;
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
public static class ERCrossGameCharacterPortService
{
    public static readonly ERCharacterParamTemplate[] DefaultParamTemplates =
    [
        new() { Name = "Soldier (Godrick c4311)", TemplateNpcParamId = 43110000, TemplateThinkParamId = 43110000, TemplateAtkParamBaseId = 4311000 },
        new() { Name = "Knight (Banished c3010)", TemplateNpcParamId = 30100000, TemplateThinkParamId = 30100000, TemplateAtkParamBaseId = 3010000 },
        new() { Name = "Elite (Crucible c2500)", TemplateNpcParamId = 25000000, TemplateThinkParamId = 25000000, TemplateAtkParamBaseId = 2500000 },
        new() { Name = "Boss (Tree Sentinel c3251)", TemplateNpcParamId = 32510000, TemplateThinkParamId = 32510000, TemplateAtkParamBaseId = 3251000 }
    ];

    // Core gameplay TAE event IDs shared safely across DS3 / SDT / ER / NR
    private static readonly HashSet<int> ErSafeCoreTaeEvents =
    [
        0,   // JumpTable
        1,   // InvokeAttackBehavior
        2,   // InvokeBulletBehavior
        5,   // InvokeCommonBehavior
        16,  // Blend / AnimSpeed
        24,  // EnableBlend
        32,  // SetWeaponStyle
        64,  // InvokeChrBehavior
        66,  // AddSpEffect
        67,  // AddSpEffectMultiplayer
        96,  // SpawnOneShotFFX
        112, // SpawnRecurringFFX
        128, // PlaySound_CenterBody
        129, // PlaySound_ByDummyPoly
        130, // PlaySound_ByDummyPoly_PlayerVoice
        131, // PlaySound_Weapon
        144, // InvokeThrow
        193, // SetOpacityKeyframe
        224, // SetTurnSpeed
        225, // SetFixedRotationDirection
        226, // SetLockOnPoint
        228, // RagdollReviveTime
        232, // AllowVerticalAim
        300, // ActivateJumpTableEarly
        301, // ConditionalJumpTable
        302, // AddSpEffect_DragonForm / Reset
        304, // InvokeThrow
        307, // InvokePCBehavior
        308, // InvokeDirectionLock
        320, // PlayerLockOn
        331, // SetSpEffect_Conditional
        500, // RootMotionScale
        600, // EnableFootIK
        700, // EnableTwistModifier
        703, // FixedRotationDirection
        705, // FacingAngleCorrection
        712, // SetDamageLevel
        715, // HideModelMask
        760  // EnableBehaviorData
    ];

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
        string overrideSkeletonName = null)
    {
        if (sourceHkxBytes == null || sourceHkxBytes.Length == 0)
            throw new ArgumentException("Source HKX bytes cannot be empty.", nameof(sourceHkxBytes));

        var raw = DCX.Is(sourceHkxBytes) ? DCX.Decompress(sourceHkxBytes).ToArray() : sourceHkxBytes;
        var profile = sourceGame == ERPortSourceGame.DS3 ? HavokProfile.DS3 : HavokProfile.NR;
        var doc = HavokFile.Read(raw, profile, sourceCompendium);

        Havok.hk2018.hkRootLevelContainer erRoot;
        if (doc.Root is Havok.hk2014.hkRootLevelContainer hk14Root)
        {
            erRoot = ConvertHk2014RootToHk2018(hk14Root, fallbackSkeletonName, overrideSkeletonName);
        }
        else if (doc.Root is Havok.hk2018.hkRootLevelContainer hk18Root)
        {
            // Clone into fresh ER hk2018 instances so no NR compendium/TYPE metadata sticks
            erRoot = CloneHk2018RootCleanly(hk18Root, fallbackSkeletonName, overrideSkeletonName);
        }
        else
        {
            throw new NotSupportedException($"Unsupported Havok root type '{doc.Root.GetType().FullName}' for ER upgrade.");
        }

        if (erRoot.m_namedVariants.Count == 0)
            return null;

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
            if (skel == null) continue;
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
            if (anim == null) continue;
            var erAnim = ConvertAnimation2014To2018(anim);
            if (erAnim != null)
            {
                animMap[anim] = erAnim;
                dst.m_animations.Add(erAnim);
            }
        }

        foreach (var binding in src.m_bindings)
        {
            if (binding == null) continue;
            Havok.hk2018.hkaAnimation boundAnim = null;
            if (binding.m_animation != null && !animMap.TryGetValue(binding.m_animation, out boundAnim))
            {
                boundAnim = ConvertAnimation2014To2018(binding.m_animation);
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

        return null;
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
                    if (skel == null) continue;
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
                    if (anim == null) continue;
                    var cloned = CloneHk2018Animation(anim);
                    if (cloned != null)
                    {
                        animMap[anim] = cloned;
                        dstAnim.m_animations.Add(cloned);
                    }
                }

                foreach (var binding in srcAnim.m_bindings)
                {
                    if (binding == null) continue;
                    Havok.hk2018.hkaAnimation boundAnim = null;
                    if (binding.m_animation != null && !animMap.TryGetValue(binding.m_animation, out boundAnim))
                        boundAnim = CloneHk2018Animation(binding.m_animation);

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

        return null;
    }

    public static TAE RemapTaeToEldenRing(
        TAE sourceTae,
        string targetChrId,
        ERTaeRemapOptions options,
        out ERTaeRemapStats stats,
        ERPortSourceGame sourceGame = ERPortSourceGame.DS3)
    {
        ArgumentNullException.ThrowIfNull(sourceTae);
        options ??= new ERTaeRemapOptions();
        stats = new ERTaeRemapStats();

        var normChr = NormalizeChrId(targetChrId);
        int chrNum = int.TryParse(normChr.TrimStart('c'), out int parsedChr) ? parsedChr : 8500;
        bool srcBigEndian = sourceTae.BigEndian;

        var erTae = new TAE
        {
            Format = TAE.TAEFormat.SDT,
            BigEndian = false,
            ID = 200000 + chrNum,
            Flags = [1, 0, 1, 2, 2, 1, 1, 1],
            SkeletonName = "skeleton.hkt",
            SibName = $"{normChr}.sib",
            EventBank = 36,
            Compression = DCX.Type.None,
            Animations = new List<TAE.Animation>()
        };

        foreach (var srcAnim in sourceTae.Animations)
        {
            stats.AnimationCount++;
            var animName = string.IsNullOrEmpty(srcAnim.AnimFileName)
                ? ""
                : Path.ChangeExtension(srcAnim.AnimFileName, ".hkt");
            var dstAnim = new TAE.Animation(
                srcAnim.ID,
                srcAnim.MiniHeader ?? new TAE.Animation.AnimMiniHeader.Standard(),
                animName)
            {
                Events = new List<TAE.Event>(),
                EventGroups = new List<TAE.EventGroup>()
            };

            var groupMap = new Dictionary<TAE.EventGroup, TAE.EventGroup>(ReferenceEqualityComparer.Instance);
            if (srcAnim.EventGroups != null)
            {
                foreach (var srcGrp in srcAnim.EventGroups)
                {
                    var dstGrp = new TAE.EventGroup(srcGrp.GroupType);
                    groupMap[srcGrp] = dstGrp;
                    dstAnim.EventGroups.Add(dstGrp);
                }
            }

            if (srcAnim.Events != null)
            {
                foreach (var srcEv in srcAnim.Events)
                {
                    if (options.StripIncompatibleEvents && !ErSafeCoreTaeEvents.Contains(srcEv.Type))
                    {
                        stats.StrippedEventCount++;
                        stats.StrippedEventTypes.Add(srcEv.Type);
                        continue;
                    }

                    var rawBytes = srcEv.GetParameterBytes(srcBigEndian);
                    var paramBytes = rawBytes != null ? (byte[])rawBytes.Clone() : Array.Empty<byte>();

                    if (sourceGame == ERPortSourceGame.DS3 && options.StripIncompatibleEvents && srcEv.Type is 96 or 112)
                    {
                        if (options.FallbackFfxId <= 0)
                        {
                            stats.StrippedEventCount++;
                            stats.StrippedEventTypes.Add(srcEv.Type);
                            continue;
                        }
                    }

                    if (options.RemapSoundsToFallback && srcEv.Type is 128 or 129 or 130 or 131 && paramBytes.Length >= 8)
                    {
                        // Sound ID is stored at offset 4 (s32 SoundID) in standard PlaySound events
                        int soundId = BitConverter.ToInt32(paramBytes, 4);
                        if (soundId != options.FallbackSoundId && soundId > 0)
                        {
                            BitConverter.TryWriteBytes(paramBytes.AsSpan(4, 4), options.FallbackSoundId);
                            stats.RemappedSoundCount++;
                        }
                    }

                    if (options.StripUnmappedVfx && srcEv.Type is 96 or 112 && paramBytes.Length >= 4)
                    {
                        if (options.FallbackFfxId <= 0)
                        {
                            stats.StrippedEventCount++;
                            stats.StrippedEventTypes.Add(srcEv.Type);
                            continue;
                        }
                        BitConverter.TryWriteBytes(paramBytes.AsSpan(0, 4), options.FallbackFfxId);
                        stats.RemappedVfxCount++;
                    }

                    if (sourceGame == ERPortSourceGame.DS3)
                    {
                        paramBytes = NormalizeDs3TaeEventBytesForEr(srcEv.Type, paramBytes);
                    }

                    var dstEv = new TAE.Event(srcEv.StartTime, srcEv.EndTime, srcEv.Type, srcEv.Unk04, paramBytes, false);
                    if (srcEv.Group != null && groupMap.TryGetValue(srcEv.Group, out var mappedGroup))
                    {
                        dstEv.Group = mappedGroup;
                    }
                    else
                    {
                        var fallbackGrp = new TAE.EventGroup(srcEv.Type);
                        dstAnim.EventGroups.Add(fallbackGrp);
                        dstEv.Group = fallbackGrp;
                    }

                    dstAnim.Events.Add(dstEv);
                    stats.KeptEventCount++;
                }
            }

            erTae.Animations.Add(dstAnim);
        }

        // ER Havok behavior graphs start in default idle a000_000000 (TAE ID 0); synthesize if source chr omitted it
        if (erTae.Animations.Count > 0 && !erTae.Animations.Any(a => a.ID == 0))
        {
            var idle0 = new TAE.Animation(0, new TAE.Animation.AnimMiniHeader.Standard(), "a000_000000.hkt")
            {
                Events = new List<TAE.Event>(),
                EventGroups = new List<TAE.EventGroup>()
            };

            var idle20 = erTae.Animations.FirstOrDefault(a => a.ID == 20);
            if (idle20?.Events != null)
            {
                foreach (var srcEv in idle20.Events)
                {
                    if (srcEv.Type is not (16 or 224))
                        continue;
                    var rawBytes = srcEv.GetParameterBytes(false);
                    var grp = new TAE.EventGroup(srcEv.Type);
                    idle0.EventGroups.Add(grp);
                    idle0.Events.Add(new TAE.Event(srcEv.StartTime, srcEv.EndTime, srcEv.Type, srcEv.Unk04, (byte[])rawBytes.Clone(), false)
                    {
                        Group = grp
                    });
                }
            }

            erTae.Animations.Insert(0, idle0);
        }

        return erTae;
    }

    private static byte[] NormalizeDs3TaeEventBytesForEr(int eventType, byte[] paramBytes)
    {
        if (paramBytes == null)
            return Array.Empty<byte>();

        // Clamp/pad parameter buffers whose DS3 struct size differs from ER EventBank 36
        switch (eventType)
        {
            case 1 when paramBytes.Length > 24:
                return paramBytes[..24];
            case 16 when paramBytes.Length > 8:
                return paramBytes[..8];
            case 96 or 112 when paramBytes.Length < 24:
            {
                var padded = new byte[24];
                Array.Copy(paramBytes, padded, paramBytes.Length);
                return padded;
            }
            case 193 when paramBytes.Length < 16:
            {
                var padded = new byte[16];
                Array.Copy(paramBytes, padded, paramBytes.Length);
                return padded;
            }
            default:
                return paramBytes;
        }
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
                foreach (var mask in usedModelMasks)
                {
                    if (mask >= 0 && mask < 32)
                        SetCellIfExists(row, $"modelDispMask{mask}", (byte)1);
                }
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
            int templateBehId = 200000000 + templateChrNum * 10000 + 100;
            int templateAtkId = templateChrNum * 1000 + 100;
            var fallbackBehId = bpParam.Rows.FirstOrDefault(r => r.ID >= 200000000 && r["refType"] is { } rtCell && rtCell.Value is byte rt && rt == 0)?.ID
                ?? bpParam.Rows[0].ID;
            var fallbackAtkId = atkNpcParam.Rows.FirstOrDefault(r => r.ID >= 1000000)?.ID ?? atkNpcParam.Rows[0].ID;
            int resolvedBehTmpl = bpParam.Rows.Any(r => r.ID == templateBehId) ? templateBehId : fallbackBehId;
            int resolvedAtkTmpl = atkNpcParam.Rows.Any(r => r.ID == templateAtkId) ? templateAtkId : fallbackAtkId;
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

    public static ERCharacterIdAllocation AllocateNextFreeCustomChrId(
        ProjectEntry erProject,
        int startChrNum = 8500)
    {
        int start = Math.Clamp(startChrNum, 8000, 9899);
        var vanillaFs = erProject?.VFS?.VanillaFS;
        var projectFs = erProject?.VFS?.ProjectFS;
        var paramsByName = erProject?.Handler?.ParamData?.PrimaryBank?.Params;

        for (int chrNum = start; chrNum <= 9899; chrNum++)
        {
            string chrId = $"c{chrNum:D4}";
            int npcId = chrNum * 10000;
            int goalId = chrNum * 100;
            int behVarId = chrNum * 10;

            var chrVfs = $"/chr/{chrId}.chrbnd.dcx";
            var luaVfs = $"/script/{goalId:D6}_battle.luabnd.dcx";

            if (vanillaFs != null && (vanillaFs.FileExists(chrVfs) || vanillaFs.FileExists(luaVfs)))
                continue;
            if (projectFs != null && (projectFs.FileExists(chrVfs) || projectFs.FileExists(luaVfs)))
                continue;

            if (paramsByName != null)
            {
                if (paramsByName.TryGetValue("ChrModelParam", out var cmp) && cmp.Rows.Any(r => r.ID == chrNum))
                    continue;
                if (paramsByName.TryGetValue("NpcParam", out var np) && np.Rows.Any(r => r.ID == npcId))
                    continue;
                if (paramsByName.TryGetValue("NpcThinkParam", out var tp) && tp.Rows.Any(r => r.ID == npcId))
                    continue;
            }

            return new ERCharacterIdAllocation(chrId, chrNum, npcId, npcId, goalId, behVarId);
        }

        const int fallback = 9900;
        return new ERCharacterIdAllocation($"c{fallback:D4}", fallback, fallback * 10000, fallback * 10000, fallback * 100, fallback * 10);
    }

    public static ERCharacterIdConflictInfo CheckTargetChrIdConflict(
        ProjectEntry erProject,
        string targetChrId,
        int npcParamId,
        int thinkParamId,
        int battleGoalId)
    {
        var normChr = NormalizeChrId(targetChrId);
        if (string.IsNullOrEmpty(normChr))
            return new ERCharacterIdConflictInfo(false, false, false, false, "Enter a valid target ChrID (e.g. c8500).");

        var vanillaFs = erProject?.VFS?.VanillaFS;
        var projectFs = erProject?.VFS?.ProjectFS;
        var paramsByName = erProject?.Handler?.ParamData?.PrimaryBank?.Params;

        int chrNum = int.TryParse(normChr.TrimStart('c'), out int p) ? p : 8500;
        int effGoalId = battleGoalId > 0 ? battleGoalId : chrNum * 100;

        var chrVfs = $"/chr/{normChr}.chrbnd.dcx";
        var luaVfs = $"/script/{effGoalId:D6}_battle.luabnd.dcx";

        bool isVanilla = vanillaFs != null && (vanillaFs.FileExists(chrVfs) || vanillaFs.FileExists(luaVfs));
        bool chrInProject = projectFs != null && projectFs.FileExists(chrVfs);
        bool luaInProject = projectFs != null && projectFs.FileExists(luaVfs);

        bool paramRowExists = false;
        if (paramsByName != null)
        {
            if (paramsByName.TryGetValue("NpcParam", out var np) && np.Rows.Any(r => r.ID == npcParamId))
                paramRowExists = true;
            if (!paramRowExists && paramsByName.TryGetValue("NpcThinkParam", out var tp) && tp.Rows.Any(r => r.ID == thinkParamId))
                paramRowExists = true;
        }

        string msg;
        if (isVanilla)
            msg = $"CONFLICT: {normChr} is a vanilla Elden Ring character. Use Auto Next Free ID so you do not replace vanilla enemies.";
        else if (chrInProject || luaInProject)
            msg = $"Existing custom character {normChr} already present in mod project. Click Auto Next Free ID or enable Overwrite.";
        else
            msg = $"Safe standalone custom ID: {normChr} (Npc {npcParamId}, Goal {effGoalId}, BehVar {chrNum * 10}).";

        return new ERCharacterIdConflictInfo(isVanilla, chrInProject || luaInProject, paramRowExists, luaInProject, msg);
    }

    public static ERCharacterPortResult PortEnemyToEldenRing(
        ProjectEntry erProject,
        ERCharacterPortRequest request,
        MapEditorView activeMapView = null,
        MapContainer activeMap = null)
    {
        var result = new ERCharacterPortResult();
        if (erProject?.VFS?.ProjectFS == null || request == null)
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

        int chrNum = int.TryParse(dstChr.TrimStart('c'), out int parsedChrNum) ? parsedChrNum : 8500;
        int battleGoalId = request.TargetBattleGoalId > 0 ? request.TargetBattleGoalId : chrNum * 100;
        var conflict = CheckTargetChrIdConflict(erProject, dstChr, request.TargetNpcParamId, request.TargetThinkParamId, battleGoalId);
        if (conflict.IsVanillaCharacter && !request.AllowReplaceVanillaId)
        {
            var suggested = AllocateNextFreeCustomChrId(erProject);
            result.Error = $"Refused to replace vanilla ER character '{dstChr}'. Pick a separate custom ID (suggested: {suggested.ChrId}).";
            return result;
        }
        if (conflict.ExistsInProject && !request.AllowOverwriteExistingId)
        {
            var suggested = AllocateNextFreeCustomChrId(erProject);
            result.Error = $"Target ID '{dstChr}' / Goal '{battleGoalId}' already exists in this project. Use Auto Next Free ID (suggested: {suggested.ChrId}) or enable Overwrite.";
            return result;
        }

        try
        {
            using var mount = ERCrossGameSourceMount.Open(request.SourceGame, request.SourceDirectory);
            result.Warnings.AddRange(mount.MountWarnings);

            var chrBytes = mount.ReadFileBytes($"/chr/{srcChr}.chrbnd.dcx");
            if (chrBytes == null || chrBytes.Length == 0)
            {
                result.Error = $"Could not find /chr/{srcChr}.chrbnd.dcx in '{request.SourceDirectory}'.";
                return result;
            }

            // 1. Convert chrbnd.dcx FLVER2s in memory first (id=300 ER physics HKX is synthesized after upgrading skeleton.hkx)
            var materialBank = erProject.Handler?.MaterialData?.PrimaryBank;
            Func<string, MATBIN> nrSourceMatbinLookup = request.SourceGame == ERPortSourceGame.Nightreign
                ? CreateLazyMatbinLookup(mount)
                : null;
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
                            nrSourceMatbinLookup);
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

            var bodyMetrics = ERCharacterPhysicsBuilder.ComputeCharacterBodyMetrics(primaryConvertedFlver);

            // 2. Port ER texture binders (_h.texbnd.dcx and _l.texbnd.dcx) from dedicated texbnds or chrbnd embedded TPFs (plus base-chr fallback)
            var hiTpfs = new List<(string Name, TPF Tpf)>();
            var loTpfs = new List<(string Name, TPF Tpf)>();

            void AddTpfsFromVfs(string vfsPath, List<(string Name, TPF Tpf)> dest)
            {
                var texBytes = mount.ReadFileBytes(vfsPath);
                if (texBytes != null && texBytes.Length > 0)
                    dest.AddRange(ERCrossGameFlverMaterialConverter.ExtractAndNormalizeTpfsFromBinder(texBytes, out _));
            }

            AddTpfsFromVfs($"/chr/{srcChr}_h.texbnd.dcx", hiTpfs);
            AddTpfsFromVfs($"/chr/{srcChr}.texbnd.dcx", hiTpfs);
            hiTpfs.AddRange(embeddedTpfs);

            AddTpfsFromVfs($"/chr/{srcChr}_l.texbnd.dcx", loTpfs);
            AddTpfsFromVfs($"/chr/{srcChr}.texbnd.dcx", loTpfs);
            loTpfs.AddRange(embeddedTpfs);

            if (hiTpfs.Count == 0)
                AddTpfsFromVfs($"/chr/{srcChr}_l.texbnd.dcx", hiTpfs);
            if (loTpfs.Count == 0)
                AddTpfsFromVfs($"/chr/{srcChr}_h.texbnd.dcx", loTpfs);

            // Fallback for variant chr IDs (e.g. c3061 sharing base c3060 textures)
            if (srcChr.Length == 5 && srcChr[0] == 'c' && char.IsDigit(srcChr[4]) && srcChr[4] != '0')
            {
                var baseChr = srcChr[..4] + "0";
                var presentHi = new HashSet<string>(
                    hiTpfs.SelectMany(t => t.Tpf.Textures.Select(x => x.Name)),
                    StringComparer.OrdinalIgnoreCase);

                bool missingAnyReferenced = referencedTextureStems.Any(stem => !presentHi.Contains(stem));
                if (hiTpfs.Count == 0 || missingAnyReferenced)
                {
                    AddTpfsFromVfs($"/chr/{baseChr}_h.texbnd.dcx", hiTpfs);
                    AddTpfsFromVfs($"/chr/{baseChr}.texbnd.dcx", hiTpfs);
                    AddTpfsFromVfs($"/chr/{baseChr}_l.texbnd.dcx", loTpfs);
                    AddTpfsFromVfs($"/chr/{baseChr}.texbnd.dcx", loTpfs);

                    var baseChrBytes = mount.ReadFileBytes($"/chr/{baseChr}.chrbnd.dcx");
                    if (baseChrBytes != null && baseChrBytes.Length > 0)
                    {
                        var baseEmbedded = ERCrossGameFlverMaterialConverter.ExtractAndNormalizeTpfsFromBinder(baseChrBytes, out _);
                        hiTpfs.AddRange(baseEmbedded);
                        loTpfs.AddRange(baseEmbedded);
                    }
                }
            }

            if (hiTpfs.Count > 0 || loTpfs.Count > 0)
            {
                if (hiTpfs.Count == 0) hiTpfs.AddRange(loTpfs);
                if (loTpfs.Count == 0) loTpfs.AddRange(hiTpfs);

                var packedHi = ERCrossGameFlverMaterialConverter.PackErChrTexBnd(dstChr, hiTpfs, "h");
                var packedLo = ERCrossGameFlverMaterialConverter.PackErChrTexBnd(dstChr, loTpfs, "l");
                var texHighVfs = $"/chr/{dstChr}_h.texbnd.dcx";
                var texLowVfs = $"/chr/{dstChr}_l.texbnd.dcx";
                erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(texHighVfs), packedHi);
                erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(texLowVfs), packedLo);
                ERCustomShapeBuilder.RegisterAssetLocatorEntry(erProject.Locator.ChrFiles, texHighVfs, $"{dstChr}_h", "texbnd");
                ERCustomShapeBuilder.RegisterAssetLocatorEntry(erProject.Locator.ChrFiles, texLowVfs, $"{dstChr}_l", "texbnd");
                result.TexBndVfsPath = texHighVfs;
                result.Notes.Add($"Packed {hiTpfs.Sum(t => t.Tpf.Textures.Count)} hi / {loTpfs.Sum(t => t.Tpf.Textures.Count)} lo texture(s) -> {texHighVfs} & {texLowVfs}.");
            }

            // 3. Port anibnd.dcx (ER compendium + skeleton/anims hk2018 + TAE EventBank 36)
            if (srcChr.Length == 5 && srcChr[0] == 'c' && char.IsDigit(srcChr[4]) && srcChr[4] != '0')
            {
                var baseChr = srcChr[..4] + "0";
                if (mount.FileExists($"/chr/{baseChr}.anibnd.dcx"))
                {
                    result.Warnings.Add($"Source character '{srcChr}' also has a base archive /chr/{baseChr}.anibnd.dcx; animations/VFX may depend on {baseChr}.");
                }
            }

            string targetBehaviorSkeletonName = "Master";
            byte[] upgradedSkeletonBytes = null;
            HavokCompendium erAniCompendium = null;
            var availableAttackAnimIds = new List<int>();
            var taeAttackJudgeIds = new HashSet<int>();

            var aniBytes = mount.ReadFileBytes($"/chr/{srcChr}.anibnd.dcx");
            if (aniBytes != null && aniBytes.Length > 0)
            {
                using var srcAniBnd = BND4.Read(aniBytes);
                var erAniBnd = new BND4
                {
                    Version = ERWorldCreatorConstants.ErBinderVersion,
                    Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                    Unicode = true,
                    Extended = 4,
                    Compression = ERWorldCreatorConstants.ErDcxType
                };

                HavokCompendium aniCompendium = null;
                var compFile = srcAniBnd.Files.FirstOrDefault(f => f.Name.EndsWith(".compendium", StringComparison.OrdinalIgnoreCase));
                if (compFile != null)
                {
                    aniCompendium = HavokFile.ReadCompendium(compFile.Bytes.ToArray(),
                        request.SourceGame == ERPortSourceGame.DS3 ? HavokProfile.DS3 : HavokProfile.NR);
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

                // Read skeleton name first so animation bindings can populate m_originalSkeletonName cleanly
                var skelEntry = srcAniBnd.Files.FirstOrDefault(f => IsSkeletonHkxEntry(f));
                if (skelEntry != null && request.UpgradeHavokSkeletonAndAnims)
                {
                    try
                    {
                        var skelRaw = DCX.Is(skelEntry.Bytes.ToArray()) ? DCX.Decompress(skelEntry.Bytes.ToArray()).ToArray() : skelEntry.Bytes.ToArray();
                        var srcProfile = request.SourceGame == ERPortSourceGame.DS3 ? HavokProfile.DS3 : HavokProfile.NR;
                        var skelDoc = HavokFile.Read(skelRaw, srcProfile, aniCompendium);
                        var detectedName = ExtractSkeletonName(skelDoc.Root);
                        if (!string.IsNullOrWhiteSpace(detectedName))
                            targetBehaviorSkeletonName = detectedName;
                    }
                    catch
                    {
                        // Keep default "Master"
                    }
                }

                string hkxFolder = hasErCompendium ? "hkx_compendium" : "hkx";
                int nextTaeId = 3000000;
                var usedAniLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool hasIdle000000 = false;
                byte[] idle20Bytes = null;
                byte[] firstAnimBytes = null;

                foreach (var f in srcAniBnd.Files)
                {
                    if (f.Name.EndsWith(".compendium", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (f.Name.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase) && request.UpgradeHavokSkeletonAndAnims)
                    {
                        try
                        {
                            bool isSkeleton = IsSkeletonHkxEntry(f);
                            var upgradedAnim = TryUpgradeHavokAnimationToEr2018(
                                f.Bytes.ToArray(),
                                request.SourceGame,
                                aniCompendium,
                                erCompendium,
                                targetBehaviorSkeletonName,
                                overrideSkeletonName: dstChr);
                            if (upgradedAnim == null)
                            {
                                result.Warnings.Add($"Skipped non-animation HKX '{Path.GetFileName(f.Name.Replace('\\', '/'))}' in anibnd.");
                                continue;
                            }

                            if (isSkeleton)
                            {
                                result.UpgradedSkeletonFiles++;
                                upgradedSkeletonBytes = upgradedAnim;
                            }
                            else
                            {
                                result.UpgradedAnimationFiles++;
                            }

                            int outId = isSkeleton ? 1000000 : f.ID;
                            if (!isSkeleton)
                            {
                                if (outId == 1000000000)
                                    hasIdle000000 = true;
                                else if (outId == 1000000020)
                                    idle20Bytes = upgradedAnim;

                                int relativeAnimId = outId >= 1000000000 ? outId - 1000000000 : outId;
                                if (relativeAnimId >= 3000 && relativeAnimId <= 3030)
                                    availableAttackAnimIds.Add(relativeAnimId);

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
                            result.Warnings.Add($"Skipped HKX '{Path.GetFileName(f.Name)}': {ex.Message}");
                        }
                    }
                    else if (f.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase) && request.RemapTae)
                    {
                        try
                        {
                            var srcTae = TAE.Read(f.Bytes.ToArray());
                            var erTae = RemapTaeToEldenRing(srcTae, dstChr, request.TaeOptions, out var taeStats, request.SourceGame);
                            AccumulateTaeStats(result.TaeStats, taeStats);
                            foreach (var anim in erTae.Animations)
                            {
                                if (anim.ID >= 3000 && anim.ID <= 3030)
                                    availableAttackAnimIds.Add((int)anim.ID);
                                if (anim.Events == null)
                                    continue;
                                foreach (var ev in anim.Events)
                                {
                                    if (ev.Type == 1)
                                    {
                                        var evBytes = ev.GetParameterBytes(false);
                                        if (evBytes != null && evBytes.Length >= 12)
                                        {
                                            int judgeId = BitConverter.ToInt32(evBytes, 8);
                                            if (judgeId >= 0 && judgeId < 1000)
                                                taeAttackJudgeIds.Add(judgeId);
                                        }
                                    }
                                }
                            }
                            int outTaeId = (f.ID is 3000000 or 5000000 or 5000001) ? nextTaeId++ : f.ID;
                            var taeLeaf = MapLeafNameForTarget(f.Name, srcChr, dstChr, $"{dstChr}_{outTaeId}.tae", usedAniLeaves);
                            erAniBnd.Files.Add(new BinderFile(
                                Binder.FileFlags.Flag1,
                                outTaeId,
                                $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\tae\{taeLeaf}",
                                erTae.Write(DCX.Type.None))
                            { CompressionType = DCX.Type.None });
                        }
                        catch (Exception ex)
                        {
                            result.Warnings.Add($"TAE remap warning for '{Path.GetFileName(f.Name)}': {ex.Message}");
                        }
                    }
                }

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

                erAniBnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
                var aniVfs = $"/chr/{dstChr}.anibnd.dcx";
                erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(aniVfs), erAniBnd.Write());
                result.AniBndVfsPath = aniVfs;
            }
            else
            {
                result.Warnings.Add($"No /chr/{srcChr}.anibnd.dcx found; exported static model only.");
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
            erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(chrVfs), erChrBnd.Write());
            ERCustomShapeBuilder.RegisterAssetLocatorEntry(erProject.Locator.ChrFiles, chrVfs, dstChr, "chrbnd");
            result.ChrBndVfsPath = chrVfs;

            // 3b. Port / generate clean retargeted ER .behbnd.dcx + dedicated /action/script/{dstChr}.hks matching dstChr
            if (TryLoadVanillaErBehBnd(erProject, request.ParamTemplate, out var tmplBehChr, out var tmplBehBytes))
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
                            erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(dstHksVfs), hksData.Value.ToArray());
                            result.HksVfsPath = dstHksVfs;
                            wroteDedicatedHks = true;
                            result.Notes.Add($"Created dedicated action script {dstHksVfs} from {tmplBehChr}.hks.");
                        }
                    }

                    var retargetedBeh = BuildRetargetedErBehBnd(tmplBehBytes, tmplBehChr, dstChr, wroteDedicatedHks);
                    var behVfs = $"/chr/{dstChr}.behbnd.dcx";
                    erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(behVfs), retargetedBeh);
                    result.BehBndVfsPath = behVfs;
                    result.Notes.Add($"Generated sanitized ER behavior graph ({tmplBehChr} -> {dstChr}) -> {behVfs}.");
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"Failed to generate {dstChr}.behbnd.dcx from {tmplBehChr}: {ex.Message}");
                }
            }
            else
            {
                result.Warnings.Add($"No vanilla ER .behbnd.dcx available in project VFS; /chr/{dstChr}.behbnd.dcx was not generated.");
            }

            // 4. Scaffold / sanitize NpcParam, NpcThinkParam, BehaviorParam, AtkParam_Npc
            if (request.ScaffoldParams)
            {
                var paramBank = erProject.Handler?.ParamData?.PrimaryBank;
                if (paramBank?.Params != null && paramBank.Params.Count > 0)
                {
                    var updated = ScaffoldEnemyParams(
                        paramBank.Params,
                        dstChr,
                        request.TargetNpcParamId,
                        request.TargetThinkParamId,
                        request.ParamTemplate,
                        ParamDirtyTracker.MarkDirty,
                        flverMaterialMasks,
                        bodyMetrics,
                        taeAttackJudgeIds,
                        battleGoalId);
                    result.UpdatedParams.AddRange(updated);
                }
                else
                {
                    result.Warnings.Add("ParamBank not loaded yet; open Param Editor to scaffold NpcParam/NpcThinkParam/AtkParam_Npc rows.");
                }
            }

            // 5. Attach ER Lua 5.0 AI battle goal binder (/script/{battleGoalId:D6}_battle.luabnd.dcx)
            if (request.AttachAiScript)
            {
                var luaVfs = $"/script/{battleGoalId:D6}_battle.luabnd.dcx";
                var goalSource = ERLuaScriptService.BuildErBattleGoalScript(
                    battleGoalId,
                    $"{dstChr}_Battle",
                    availableAttackAnimIds,
                    bodyMetrics.MeleeAttackRange);
                var packed = ERLuaScriptService.BuildErBattleLuaBnd(battleGoalId, goalSource);
                erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(luaVfs), packed);
                result.LuaBndVfsPath = luaVfs;
                result.Notes.Add($"Generated ER Lua 5.0 AI battle goal -> {luaVfs} (goalId={battleGoalId}, logicId=10000).");
            }

            // 6. Refresh Smithbox resource cache and any loaded map entities using dstChr
            InvalidateAndRefreshCharacterVisuals(erProject, dstChr, activeMapView, activeMap);

            // 7. Optional immediate spawn in active ER map
            if (request.SpawnInActiveMap && activeMapView != null && activeMap != null)
            {
                var spawnRes = EREnemyImporterService.PlaceEnemyInMap(activeMapView, activeMap, new EREnemyPlacementRequest
                {
                    ChrId = dstChr,
                    NpcParamId = request.TargetNpcParamId,
                    ThinkParamId = request.TargetThinkParamId,
                    TalkId = -1,
                    Position = request.SpawnPosition,
                    PullDependencies = false
                });
                if (spawnRes.Success)
                    result.Notes.Add($"Spawned in active map: {spawnRes.PartName} (EntityID={spawnRes.EntityId}).");
                else
                    result.Warnings.Add($"Port succeeded, but map spawn failed: {spawnRes.Error}");
            }

            result.TargetChrId = dstChr;
            result.TargetNpcParamId = request.TargetNpcParamId;
            result.TargetThinkParamId = request.TargetThinkParamId;
            result.TargetBattleGoalId = battleGoalId;
            result.TargetBehaviorVariationId = chrNum * 10;
            result.Success = true;
            result.Summary = $"Ported {request.SourceGame} {srcChr} -> {dstChr} (Goal {battleGoalId}, BehVar {chrNum * 10}) | Skel={result.UpgradedSkeletonFiles} | Anims={result.UpgradedAnimationFiles} | Params={result.UpdatedParams.Count}";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"Character port failed: {ex.Message}";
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

    private static Func<string, MATBIN> CreateLazyMatbinLookup(ERCrossGameSourceMount mount)
    {
        var entriesByStem = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in new[] { "/material/allmaterial.matbinbnd.dcx", "/material/allmaterial_dlc02.matbinbnd.dcx" })
        {
            var bndBytes = mount.ReadFileBytes(candidate);
            if (bndBytes == null || bndBytes.Length == 0)
                continue;

            try
            {
                using var bnd = BND4.Read(bndBytes);
                foreach (var f in bnd.Files)
                {
                    var stem = Path.GetFileNameWithoutExtension((f.Name ?? "").Replace('\\', '/'));
                    if (!string.IsNullOrWhiteSpace(stem) && !entriesByStem.ContainsKey(stem))
                        entriesByStem[stem] = f.Bytes.ToArray();
                }
            }
            catch
            {
                // Ignore optional source matbinbnd failures
            }
        }

        if (entriesByStem.Count == 0)
            return null;

        var parsedCache = new Dictionary<string, MATBIN>(StringComparer.OrdinalIgnoreCase);
        return stem =>
        {
            if (string.IsNullOrWhiteSpace(stem))
                return null;
            if (parsedCache.TryGetValue(stem, out var cached))
                return cached;
            if (!entriesByStem.TryGetValue(stem, out var raw))
                return null;
            try
            {
                var mb = MATBIN.Read(raw);
                parsedCache[stem] = mb;
                return mb;
            }
            catch
            {
                return null;
            }
        };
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

    private static string ExtractSkeletonName(IHavokObject rootObj)
    {
        if (rootObj is Havok.hk2014.hkRootLevelContainer r14)
        {
            return r14.m_namedVariants
                .Select(v => v.m_variant)
                .OfType<Havok.hk2014.hkaAnimationContainer>()
                .SelectMany(c => c.m_skeletons)
                .Select(s => s?.m_name)
                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        }
        if (rootObj is Havok.hk2018.hkRootLevelContainer r18)
        {
            return r18.m_namedVariants
                .Select(v => v.m_variant)
                .OfType<Havok.hk2018.hkaAnimationContainer>()
                .SelectMany(c => c.m_skeletons)
                .Select(s => s?.m_name)
                .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        }
        return null;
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
        return trimmed.StartsWith('c') ? trimmed : $"c{trimmed}";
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
