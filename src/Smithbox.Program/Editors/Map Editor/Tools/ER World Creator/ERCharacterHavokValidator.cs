using Havok.hk2018;
using StudioCore.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>Checks the ER objects that will actually be bound by the character and physics binders.</summary>
internal static class ERCharacterHavokValidator
{
    // An iterative walk also handles deeply nested input without taking down the editor on a cycle.
    internal static List<int> ParentFirstOrder(hkaSkeleton skeleton)
    {
        int n = skeleton.m_bones.Count;
        if (n == 0 || n > short.MaxValue || skeleton.m_referencePose.Count != n || skeleton.m_parentIndices.Count != n)
            throw new InvalidDataException($"Skeleton '{skeleton.m_name}' has {n} bones, {skeleton.m_parentIndices.Count} parents and {skeleton.m_referencePose.Count} poses. Supply a complete rig.");

        var state = new byte[n];
        var path = new Stack<int>();
        var order = new List<int>(n);
        for (int i = 0; i < n; i++)
        {
            int current = i;
            while (current != -1)
            {
                if (current < 0 || current >= n || state[current] == 1)
                    throw new InvalidDataException($"Skeleton '{skeleton.m_name}' has an invalid parent or cycle at bone {current}.");
                if (state[current] == 2)
                    break;
                state[current] = 1;
                path.Push(current);
                current = skeleton.m_parentIndices[current];
            }
            while (path.TryPop(out int index))
            {
                state[index] = 2;
                order.Add(index);
            }
        }
        return order;
    }

    internal static void Validate(hkaAnimationContainer container, hkaSkeleton target)
    {
        foreach (var skeleton in container.m_skeletons)
            ParentFirstOrder(skeleton);

        if (container.m_skeletons.Count == 0 && container.m_animations.Count == 0)
            throw new InvalidDataException("Empty hkaAnimationContainer. Supply a skeleton or a bound animation.");
        if (container.m_animations.Count > 0 && container.m_bindings.Count == 0)
            throw new InvalidDataException("Animation tracks have no binding. Supply the matching hkaAnimationBinding.");

        foreach (var binding in container.m_bindings)
        {
            var animation = binding.m_animation;
            if (animation == null || !container.m_animations.Contains(animation))
                throw new InvalidDataException("Animation track binding does not reference a clip in the container.");
            var rig = target ?? container.m_skeletons.FirstOrDefault(s => s.m_name == binding.m_originalSkeletonName);
            if (rig == null && container.m_skeletons.Count == 1)
                rig = container.m_skeletons[0];
            CheckTracks("bone", animation.m_numberOfTransformTracks, binding.m_transformTrackToBoneIndices, rig?.m_bones.Count);
            CheckTracks("float slot", animation.m_numberOfFloatTracks, binding.m_floatTrackToFloatSlotIndices, rig?.m_floatSlots.Count);
        }

        foreach (var animation in container.m_animations)
        {
            if (!container.m_bindings.Any(b => b.m_animation == animation))
                throw new InvalidDataException("Animation tracks are not referenced by any binding.");
            int tracks = animation.m_numberOfTransformTracks;
            int floats = animation.m_numberOfFloatTracks;
            if (tracks <= 0 || floats < 0 || !float.IsFinite(animation.m_duration) || animation.m_duration < 0)
                throw new InvalidDataException($"Invalid animation track counts ({tracks}, {floats}) or duration {animation.m_duration}.");

            if (animation is hkaInterleavedUncompressedAnimation clip)
            {
                if (clip.m_transforms.Count == 0 || clip.m_transforms.Count % tracks != 0 ||
                    clip.m_floats.Count != (long)(clip.m_transforms.Count / tracks) * floats)
                    throw new InvalidDataException($"Incomplete interleaved frames. Found {clip.m_transforms.Count} transforms and {clip.m_floats.Count} floats for {tracks} transform and {floats} float tracks.");
            }
            else if (animation is hkaSplineCompressedAnimation spline)
            {
                long maskBytes = tracks * 4L + floats;
                if (spline.m_numFrames <= 0 || spline.m_numBlocks <= 0 || spline.m_maxFramesPerBlock <= 0 ||
                    maskBytes > spline.m_data.Count / spline.m_numBlocks ||
                    (spline.m_blockOffsets.Count != 0 && spline.m_blockOffsets.Count != spline.m_numBlocks) ||
                    (floats > 0 && (spline.m_floatBlockOffsets.Count != spline.m_numBlocks || spline.m_blockOffsets.Count != spline.m_numBlocks)) ||
                    spline.m_blockOffsets.Any(offset => offset + maskBytes > spline.m_data.Count))
                    throw new InvalidDataException("Invalid spline frame, block or track mask lengths. Supply the complete animation HKX.");

                // Resolve the actual compressed tracks using the same readers as the viewport.
                var data = spline.m_data.ToArray();
                try
                {
                    SplineCompressedAnimation.ReadSplineCompressedAnimByteBlock(false, data, tracks, spline.m_numBlocks, spline.m_blockOffsets, floats);
                    SplineCompressedAnimation.ReadSplineCompressedFloatBlocks(false, data, tracks, floats, spline.m_blockOffsets, spline.m_floatBlockOffsets);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException($"Could not decode spline tracks. Check the source HKX. {ex.Message}", ex);
                }
            }
        }
    }

    private static void CheckTracks(string name, int count, List<short> map, int? slots)
    {
        // Havok.Shared.IHavokAnimationBinding defines an empty map as identity, not zero tracks.
        if (map.Count == 0 ? count > slots : map.Count != count || map.Any(i => i < 0 || i >= slots))
            throw new InvalidDataException($"Invalid {name} track map ({count} tracks, {map.Count} indices, {slots?.ToString() ?? "unknown"} slots). Check that the clip matches skeleton.hkx.");
    }
}
