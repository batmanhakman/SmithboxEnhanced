using Havok;
using Havok.Files;
using Havok.Formats.Tagfile;
using Havok.hk2018;
using SoulsFormats;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed record ERCharacterBodyMetrics(
    Vector3 BoundsMin,
    Vector3 BoundsMax,
    float HitHeight,
    float HitRadius,
    float ChrHitHeight,
    float ChrHitRadius,
    short LockGazePoint0,
    short LockGazePoint1,
    byte LockDist,
    byte HitStopType,
    float MeleeAttackRange);

/// <summary>
/// Synthesizes standalone Elden Ring Havok 2018 character physics/ragdoll HKX files
/// (id=300 {chr}.hkx inside {chr}.chrbnd.dcx) and derives NpcParam capsule metrics from
/// the character's FLVER2 geometry and Havok animation skeleton.
/// </summary>
public static class ERCharacterPhysicsBuilder
{
    private const int MaxRagdollBones = 20;
    private const int MinRagdollBones = 6;

    // Preferred structural bone names across FromSoftware humanoid/boss rigs (DS3, ER, NR)
    private static readonly string[] PreferredBoneTokens =
    [
        "pelvis", "root", "hip", "spine", "chest", "torso", "neck", "head",
        "thigh", "calf", "shin", "foot", "clavicle", "upperarm", "shoulder", "forearm", "elbow", "hand", "tail"
    ];

    // M5's converted skinned vertices are in model space. Rigid vertices still use their node's frame.
    private static IEnumerable<(int Node, Vector3 Position)> ModelSpaceVertices(FLVER2 flver)
    {
        Matrix4x4[] worlds = null;
        foreach (var mesh in flver.Meshes)
        {
            if (mesh?.Vertices == null)
                continue;
            if (mesh.UseBoneWeights)
            {
                foreach (var v in mesh.Vertices)
                {
                    int strongest = 0;
                    for (int i = 1; i < 4; i++)
                        if (v.BoneWeights[i] > v.BoneWeights[strongest])
                            strongest = i;
                    yield return (v.BoneIndices[strongest], v.Position);
                }
                continue;
            }

            worlds ??= ERCrossGameFlverMaterialConverter.GetNodeWorldTransforms(flver);
            bool usesNormalW = ERCrossGameFlverMaterialConverter.UsesNormalW(flver, mesh);
            foreach (var v in mesh.Vertices)
            {
                int node = usesNormalW ? v.NormalW : mesh.NodeIndex;
                yield return (node, (uint)node < (uint)worlds.Length ? Vector3.Transform(v.Position, worlds[node]) : v.Position);
            }
        }
    }

    public static ERCharacterBodyMetrics ComputeCharacterBodyMetrics(FLVER2 flver)
    {
        if (flver == null)
        {
            return new ERCharacterBodyMetrics(
                Vector3.Zero, new Vector3(0, 2.4f, 0),
                2.4f, 0.55f, 2.4f, 0.50f,
                -1, -1, 45, 0, 4.0f);
        }

        Vector3 bMin = new(float.MaxValue);
        Vector3 bMax = new(float.MinValue);
        var sumPos = Vector3.Zero;
        int vertCount = 0;

        foreach (var (_, position) in ModelSpaceVertices(flver))
        {
            bMin = Vector3.Min(bMin, position);
            bMax = Vector3.Max(bMax, position);
            sumPos += position;
            vertCount++;
        }

        if (vertCount == 0)
        {
            bMin = flver.Header.BoundingBoxMin;
            bMax = flver.Header.BoundingBoxMax;
        }

        var size = bMax - bMin;
        if (size.Y < 0.25f)
        {
            bMin = new Vector3(-0.5f, 0f, -0.5f);
            bMax = new Vector3(0.5f, 2.4f, 0.5f);
            size = bMax - bMin;
        }

        float p80Radius = 0.55f;
        if (vertCount > 0)
        {
            float cx = sumPos.X / vertCount;
            float cz = sumPos.Z / vertCount;
            var radii = new List<float>(vertCount);
            foreach (var (_, position) in ModelSpaceVertices(flver))
            {
                float dx = position.X - cx;
                float dz = position.Z - cz;
                radii.Add(MathF.Sqrt(dx * dx + dz * dz));
            }
            radii.Sort();
            int idx = Math.Clamp((int)(radii.Count * 0.75f), 0, radii.Count - 1);
            p80Radius = radii[idx];
        }
        else
        {
            p80Radius = MathF.Max(size.X, size.Z) * 0.30f;
        }

        float hitHeight = Math.Clamp(size.Y * 0.85f, 1.5f, 7.5f);
        float chrHitHeight = Math.Clamp(size.Y * 0.80f, 1.4f, 7.0f);
        float hitRadius = Math.Clamp(p80Radius, 0.50f, 2.4f);
        float chrHitRadius = Math.Clamp(p80Radius * 0.85f, 0.45f, 2.1f);

        short lock0 = -1;
        short lock1 = -1;
        if (flver.Dummies != null && flver.Dummies.Count > 0)
        {
            if (flver.Dummies.Any(d => d.ReferenceID == 220))
                lock0 = 220;
            else if (flver.Dummies.Any(d => d.ReferenceID == 200))
                lock0 = 200;

            if (flver.Dummies.Any(d => d.ReferenceID == 221))
                lock1 = 221;
        }

        byte lockDist = (byte)(hitHeight >= 3.2f ? 80 : 45);
        byte hitStopType = (byte)(hitHeight >= 3.2f ? 2 : 0);
        float meleeRange = Math.Clamp(hitRadius * 2.2f + 1.8f, 3.2f, 8.5f);

        return new ERCharacterBodyMetrics(
            bMin, bMax,
            hitHeight, hitRadius, chrHitHeight, chrHitRadius,
            lock0, lock1, lockDist, hitStopType, meleeRange);
    }

    public static byte[] BuildErCharacterPhysicsHkx(
        byte[] erSkeletonHkxBytes,
        HavokCompendium erCompendium,
        FLVER2 flver)
    {
        hkaSkeleton skel = null;
        if (erSkeletonHkxBytes != null)
        {
            try
            {
                var raw = DCX.Is(erSkeletonHkxBytes) ? DCX.Decompress(erSkeletonHkxBytes).ToArray() : erSkeletonHkxBytes;
                var doc = HavokFile.Read(raw, HavokProfile.ER, erCompendium);
                if (doc.Sdk != HavokSdk.Hk2018 || doc.Container != HavokContainer.Tagfile)
                    throw new InvalidDataException("Expected an ER Havok 2018 tagfile.");
                skel = doc.ObjectsOf<hkaSkeleton>().Single();
            }
            catch (Exception ex)
            {
                throw new InvalidDataException($"Cannot build ragdoll from skeleton.hkx. Check the ER skeleton and compendium. {ex.Message}", ex);
            }
        }

        return BuildErCharacterPhysicsHkx(skel, flver);
    }

    public static byte[] BuildErCharacterPhysicsHkx(hkaSkeleton animSkeleton, FLVER2 flver)
    {
        var metrics = ComputeCharacterBodyMetrics(flver);
        var sourceSkel = animSkeleton != null
            ? CloneSkeletonAsMaster(animSkeleton)
            : BuildSkeletonFromFlverNodes(flver);

        int boneCount = sourceSkel.m_bones.Count;
        var modelPos = new Vector3[boneCount];
        var modelRot = new Quaternion[boneCount];
        ComputeModelSpaceBoneTransforms(sourceSkel, modelPos, modelRot);

        var (boneRadii, boneVertCounts) = EstimatePerBoneInfluence(flver, sourceSkel, modelPos, metrics);
        var selectedIndices = SelectRagdollBones(sourceSkel, modelPos, boneVertCounts);

        // Build ragdoll skeleton & parent links restricted to selected bones
        var ragdollSkel = new hkaSkeleton { m_name = "Ragdoll_Pelvis001" };
        var selectedToRag = new Dictionary<int, int>();
        var ragToAnim = new List<int>(selectedIndices.Count);

        for (int r = 0; r < selectedIndices.Count; r++)
        {
            int aIdx = selectedIndices[r];
            selectedToRag[aIdx] = r;
            ragToAnim.Add(aIdx);
        }

        for (int r = 0; r < selectedIndices.Count; r++)
        {
            int aIdx = selectedIndices[r];
            int ragParent = -1;
            if (r > 0)
            {
                int cur = sourceSkel.m_parentIndices[aIdx];
                while (cur >= 0 && cur < boneCount)
                {
                    if (selectedToRag.TryGetValue(cur, out int rp))
                    {
                        ragParent = rp;
                        break;
                    }
                    cur = sourceSkel.m_parentIndices[cur];
                }
                if (ragParent < 0)
                    ragParent = 0;
            }

            var rawBoneName = sourceSkel.m_bones[aIdx].m_name ?? $"Bone_{aIdx}";
            ragdollSkel.m_bones.Add(new hkaBone
            {
                m_name = $"Ragdoll_{rawBoneName}001",
                m_lockTranslation = true
            });
            ragdollSkel.m_parentIndices.Add((short)ragParent);

            Vector3 localPos;
            Quaternion localRot;
            if (ragParent < 0)
            {
                localPos = modelPos[aIdx];
                localRot = modelRot[aIdx];
            }
            else
            {
                int pAnimIdx = ragToAnim[ragParent];
                var invParentRot = Quaternion.Conjugate(NormalizeOrIdentity(modelRot[pAnimIdx]));
                localPos = Vector3.Transform(modelPos[aIdx] - modelPos[pAnimIdx], invParentRot);
                localRot = NormalizeOrIdentity(invParentRot * modelRot[aIdx]);
            }

            ragdollSkel.m_referencePose.Add(new hkQsTransform
            {
                m_translation = new Vector4(localPos, 0f),
                m_rotation = localRot,
                m_scale = new Vector4(1f, 1f, 1f, 0f)
            });
        }

        // Build primary child lookup among ragdoll bones so capsules span along limbs naturally
        var childrenOfRag = Enumerable.Range(0, selectedIndices.Count).Select(_ => new List<int>()).ToArray();
        for (int r = 1; r < selectedIndices.Count; r++)
        {
            int p = ragdollSkel.m_parentIndices[r];
            if (p >= 0 && p < selectedIndices.Count)
                childrenOfRag[p].Add(r);
        }

        var animContainer = new hkaAnimationContainer();
        animContainer.m_skeletons.Add(sourceSkel);
        animContainer.m_skeletons.Add(ragdollSkel);

        var sysData = new hknpPhysicsSystemData
        {
            m_name = "Default Physics System Data"
        };

        float defaultTorsoRadius = Math.Clamp(metrics.HitRadius * 0.45f, 0.20f, 1.15f);
        float maxLimbRadius = Math.Clamp(metrics.HitRadius * 0.55f, 0.22f, 1.0f);

        for (int r = 0; r < selectedIndices.Count; r++)
        {
            int aIdx = ragToAnim[r];
            var boneName = ragdollSkel.m_bones[r].m_name;
            var mPos = modelPos[aIdx];
            var mRot = NormalizeOrIdentity(modelRot[aIdx]);
            var invRot = Quaternion.Conjugate(mRot);

            float capRadius = r == 0
                ? Math.Clamp(MathF.Max(boneRadii[aIdx], defaultTorsoRadius), 0.20f, 1.25f)
                : Math.Clamp(boneRadii[aIdx] > 0.05f ? boneRadii[aIdx] : defaultTorsoRadius * 0.55f, 0.10f, maxLimbRadius);

            Vector3 localA;
            Vector3 localB;
            if (r == 0)
            {
                float halfLen = Math.Clamp(metrics.HitHeight * 0.14f, 0.08f, 0.45f);
                localA = new Vector3(0f, halfLen, 0f);
                localB = new Vector3(0f, -halfLen, 0f);
            }
            else if (childrenOfRag[r].Count > 0)
            {
                int primaryChildAnim = ragToAnim[childrenOfRag[r][0]];
                Vector3 toChildLocal = Vector3.Transform(modelPos[primaryChildAnim] - mPos, invRot);
                float len = toChildLocal.Length();
                if (len > 0.08f)
                {
                    var dir = toChildLocal / len;
                    localA = dir * MathF.Min(0.08f, len * 0.15f);
                    localB = dir * MathF.Max(0.10f, len * 0.85f);
                }
                else
                {
                    localA = new Vector3(0.04f, 0f, 0f);
                    localB = new Vector3(0.16f, 0f, 0f);
                }
            }
            else
            {
                // Leaf bone: orient capsule gently along parent->child direction
                int pAnim = ragToAnim[ragdollSkel.m_parentIndices[r]];
                Vector3 fromParentLocal = Vector3.Transform(mPos - modelPos[pAnim], invRot);
                float len = fromParentLocal.Length();
                var dir = len > 0.02f ? fromParentLocal / len : Vector3.UnitY;
                float span = Math.Clamp(len * 0.35f, 0.08f, 0.35f);
                localA = -dir * (span * 0.3f);
                localB = dir * (span * 0.7f);
            }

            sysData.m_materials.Add(CreateDefaultRagdollMaterial());
            sysData.m_motionProperties.Add(CreateDefaultMotionProperties());
            sysData.m_bodyCinfos.Add(new hknpPhysicsSystemData.bodyCinfoWithAttachment
            {
                m_attachedBody = -1,
                m_shape = CreateCapsuleShape(localA, localB, capRadius),
                m_flags = 0,
                m_collisionCntrl = 0,
                m_collisionFilterInfo = ComputeCollisionFilterInfo(r, ragdollSkel.m_parentIndices[r]),
                m_materialId = (ushort)r,
                m_qualityId = 255,
                m_name = boneName,
                m_userData = 0,
                m_motionType = 2,
                m_position = new Vector4(mPos, 1f),
                m_orientation = mRot,
                m_linearVelocity = Vector4.Zero,
                m_angularVelocity = Vector4.Zero,
                m_mass = r == 0 ? 40.0f : 25.0f,
                m_massDistribution = null,
                m_dragProperties = null,
                m_motionPropertiesId = (ushort)r,
                m_desiredBodyId = new hknpBodyId { m_serialAndIndex = 0xFFFFFFu },
                m_motionId = 0x7FFFFFFFu,
                m_collisionLookAheadDistance = 0f,
                m_localFrame = null,
                m_activationPriority = 0
            });

            if (r > 0)
            {
                int pRag = ragdollSkel.m_parentIndices[r];
                int pAnim = ragToAnim[pRag];
                sysData.m_constraintCinfos.Add(new hknpConstraintCinfo
                {
                    m_name = $"hkRagdollConstraint{r:D3}",
                    m_bodyA = new hknpBodyId { m_serialAndIndex = (uint)r },
                    m_bodyB = new hknpBodyId { m_serialAndIndex = (uint)pRag },
                    m_flags = hknpConstraint.FlagsEnum.NO_FLAGS,
                    m_desiredConstraintId = new hknpConstraintId { m_value = 0u },
                    m_constraintGroupId = new hknpConstraintGroupId { m_value = 0u },
                    m_constraintData = CreateRagdollConstraintData(
                        mPos, mRot,
                        modelPos[pAnim], NormalizeOrIdentity(modelRot[pAnim]))
                });
            }
        }

        var sceneData = new hknpPhysicsSceneData();
        sceneData.m_systemDatas.Add(sysData);

        var ragdollData = new hknpRagdollData
        {
            m_skeleton = ragdollSkel,
            m_materials = sysData.m_materials,
            m_motionProperties = sysData.m_motionProperties,
            m_bodyCinfos = sysData.m_bodyCinfos,
            m_constraintCinfos = sysData.m_constraintCinfos,
            m_name = "Ragdoll_Pelvis001",
            m_microStepMultiplier = 1
        };
        for (int r = 0; r < selectedIndices.Count; r++)
            ragdollData.m_boneToBodyMap.Add(r);

        var animToRagMapper = BuildSkeletonMapper(sourceSkel, ragdollSkel, ragToAnim, forwardAnimToRag: true);
        var ragToAnimMapper = BuildSkeletonMapper(ragdollSkel, sourceSkel, ragToAnim, forwardAnimToRag: false);

        var root = new hkRootLevelContainer
        {
            m_namedVariants =
            [
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "Merged Animation Container",
                    m_className = "hkaAnimationContainer",
                    m_variant = animContainer
                },
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "Physics Scene Data",
                    m_className = "hknpPhysicsSceneData",
                    m_variant = sceneData
                },
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "Physics Ragdoll",
                    m_className = "hknpRagdollData",
                    m_variant = ragdollData
                },
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "SkeletonMapper",
                    m_className = "hkaSkeletonMapper",
                    m_variant = animToRagMapper
                },
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "SkeletonMapper",
                    m_className = "hkaSkeletonMapper",
                    m_variant = ragToAnimMapper
                }
            ]
        };

        var serializer = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018);
        return serializer.Write(root);
    }

    private static uint ComputeCollisionFilterInfo(int bodyIndex, short parentBodyIndex)
    {
        if (bodyIndex == 0 || parentBodyIndex < 0)
            return 0x8020u;

        // Bit 15 sets ragdoll self-collision filtering groups; upper bits prevent parent-child adjacent overlap
        uint grp = (uint)((bodyIndex & 0x1F) + 1) << 5;
        uint mask = (uint)((parentBodyIndex & 0x1F) + 1) << 10;
        return 0x8000u | mask | grp;
    }

    private static hknpMaterial CreateDefaultRagdollMaterial()
    {
        return new hknpMaterial
        {
            m_name = "",
            m_isExclusive = 0,
            m_flags = 0,
            m_triggerType = hknpMaterial.TriggerType.TRIGGER_TYPE_NONE,
            m_triggerManifoldTolerance = new hkUFloat8 { m_value = 0 },
            m_dynamicFriction = 1.0f,
            m_staticFriction = 1.0f,
            m_restitution = 0.0f,
            m_frictionCombinePolicy = hknpMaterial.CombinePolicy.COMBINE_MIN,
            m_restitutionCombinePolicy = hknpMaterial.CombinePolicy.COMBINE_MAX,
            m_weldingTolerance = 0.05f,
            m_maxContactImpulse = 3.40282e+38f,
            m_fractionOfClippedImpulseToApply = 1.0f,
            m_massChangerCategory = hknpMaterial.MassChangerCategory.MASS_CHANGER_IGNORE,
            m_massChangerHeavyObjectFactor = 1.0f,
            m_softContactForceFactor = 0.0f,
            m_softContactDampFactor = 0.0f,
            m_softContactSeparationVelocity = new hkUFloat8 { m_value = 0 },
            m_surfaceVelocity = null,
            m_disablingCollisionsBetweenCvxCvxDynamicObjectsDistance = 5.0f,
            m_userData = 0
        };
    }

    private static hknpMotionProperties CreateDefaultMotionProperties()
    {
        return new hknpMotionProperties
        {
            m_isExclusive = 0,
            m_flags = 0,
            m_gravityFactor = 1.0f,
            m_timeFactor = 1.0f,
            m_maxLinearSpeed = 200.0f,
            m_maxAngularSpeed = 100.0f,
            m_linearDamping = 0.5f,
            m_angularDamping = 1.0f,
            m_solverStabilizationSpeedThreshold = 0.0f,
            m_solverStabilizationSpeedReduction = 0.0f,
            m_deactivationSettings = new hknpMotionProperties.DeactivationSettings
            {
                m_maxDistSqrd = 0.0025f,
                m_maxRotSqrd = 0.0025f,
                m_invBlockSize = 1.0f,
                m_pathingUpperThreshold = 26623,
                m_pathingLowerThreshold = -26213,
                m_numDeactivationFrequencyPasses = 4,
                m_deactivationVelocityScaleSquare = 115,
                m_minimumPathingVelocityScaleSquare = 117,
                m_spikingVelocityScaleThresholdSquared = 6,
                m_minimumSpikingVelocityScaleSquared = 115
            },
            m_fullCastSettings = new hknpMotionProperties.FullCastSettings
            {
                m_minSeparation = -0.5f,
                m_minExtraSeparation = -0.125f,
                m_toiSeparation = -0.25f,
                m_toiExtraSeparation = -0.0875f,
                m_toiAccuracy = 0.01f,
                m_relativeSafeDeltaTime = 0.025f,
                m_absoluteSafeDeltaTime = 0.000025f,
                m_keepTime = 0.05f,
                m_keepDistance = 0.05f,
                m_maxIterations = 5
            }
        };
    }

    private static hknpCapsuleShape CreateCapsuleShape(Vector3 a, Vector3 b, float radius)
    {
        var delta = b - a;
        if (delta.LengthSquared() < 1e-6f)
            b = a + new Vector3(0f, 0.04f, 0f);

        var axis = Vector3.Normalize(b - a);
        var upSeed = MathF.Abs(Vector3.Dot(axis, Vector3.UnitY)) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        var ortho1 = Vector3.Normalize(Vector3.Cross(axis, upSeed));
        var ortho2 = Vector3.Normalize(Vector3.Cross(axis, ortho1));

        float eps = MathF.Max(0.001f, radius * 0.01f);
        var pMin = a - axis * eps;
        var pMax = b + axis * eps;

        var shape = new hknpCapsuleShape
        {
            m_a = new Vector4(a, radius),
            m_b = new Vector4(b, 0f),
            m_convexRadius = radius,
            m_maxAllowedPenetration = MathF.Max(0.02f, radius * 0.33f),
            m_type = hknpShapeType.Enum.CAPSULE,
            m_dispatchType = hknpCollisionDispatchType.Enum.CONVEX,
            m_numShapeKeyBits = 0,
            m_flags = hknpShape.FlagsEnum.IS_CONVEX_SHAPE
                | hknpShape.FlagsEnum.IS_CONVEX_POLYTOPE_SHAPE
                | hknpShape.FlagsEnum.SUPPORTS_COLLISIONS_WITH_INTERIOR_TRIANGLES
                | hknpShape.FlagsEnum.USE_NORMAL_TO_FIND_SUPPORT_PLANE
                | hknpShape.FlagsEnum.USE_SMALL_FACE_INDICES,
            m_userData = 0,
            m_connectivity = null,
            m_properties = new hkRefCountedProperties(),
            m_propertyBag = new hkPropertyBag()
        };

        // 8 vertices of the thin capsule-axis bounding polytope (matches ER hknpCapsuleShape layout)
        shape.m_vertices.Add(new Vector4(pMax + (ortho1 + ortho2) * eps, 0.5f));
        shape.m_vertices.Add(new Vector4(pMin + (ortho1 + ortho2) * eps, 0.5f));
        shape.m_vertices.Add(new Vector4(pMax + (-ortho1 + ortho2) * eps, 0.5f));
        shape.m_vertices.Add(new Vector4(pMin + (-ortho1 + ortho2) * eps, 0.5f));
        shape.m_vertices.Add(new Vector4(pMax + (ortho1 - ortho2) * eps, 0.5f));
        shape.m_vertices.Add(new Vector4(pMin + (ortho1 - ortho2) * eps, 0.5f));
        shape.m_vertices.Add(new Vector4(pMax + (-ortho1 - ortho2) * eps, 0.5f));
        shape.m_vertices.Add(new Vector4(pMin + (-ortho1 - ortho2) * eps, 0.5f));

        // 6 bounding planes (normal.xyz, -dot(normal, pointOnPlane))
        shape.m_planes.Add(new Vector4(axis, -Vector3.Dot(axis, pMax)));
        shape.m_planes.Add(new Vector4(-axis, -Vector3.Dot(-axis, pMin)));
        shape.m_planes.Add(new Vector4(ortho1, -Vector3.Dot(ortho1, a + ortho1 * eps)));
        shape.m_planes.Add(new Vector4(-ortho1, -Vector3.Dot(-ortho1, a - ortho1 * eps)));
        shape.m_planes.Add(new Vector4(ortho2, -Vector3.Dot(ortho2, a + ortho2 * eps)));
        shape.m_planes.Add(new Vector4(-ortho2, -Vector3.Dot(-ortho2, a - ortho2 * eps)));

        for (int f = 0; f < 6; f++)
        {
            shape.m_faces.Add(new hknpConvexPolytopeShape.Face
            {
                m_firstIndex = (ushort)(f * 4),
                m_numIndices = 4,
                m_minHalfAngle = 4
            });
        }

        shape.m_indices.AddRange(
        [
            2, 6, 4, 0,
            1, 5, 7, 3,
            1, 0, 4, 5,
            7, 6, 2, 3,
            3, 2, 0, 1,
            7, 5, 4, 6
        ]);

        return shape;
    }

    private static hkpRagdollConstraintData CreateRagdollConstraintData(
        Vector3 childModelPos,
        Quaternion childModelRot,
        Vector3 parentModelPos,
        Quaternion parentModelRot)
    {
        var invParent = Quaternion.Conjugate(NormalizeOrIdentity(parentModelRot));
        var relRot = NormalizeOrIdentity(invParent * NormalizeOrIdentity(childModelRot));
        var transformB = Matrix4x4.CreateFromQuaternion(relRot);
        var relPos = Vector3.Transform(childModelPos - parentModelPos, invParent);
        transformB.M41 = relPos.X;
        transformB.M42 = relPos.Y;
        transformB.M43 = relPos.Z;

        static hkpPositionConstraintMotor CreateDefaultMotor() => new()
        {
            m_tau = 0.8f,
            m_damping = 1.0f,
            m_proportionalRecoveryVelocity = 5.0f,
            m_constantRecoveryVelocity = 0.2f,
            m_minForce = -1000000.0f,
            m_maxForce = 100.0f,
            m_type = hkpConstraintMotor.MotorType.TYPE_POSITION
        };

        static hkpRagdollMotorConstraintAtom CreateDefaultMotorsAtom()
        {
            var atom = new hkpRagdollMotorConstraintAtom
            {
                m_type = hkpConstraintAtom.AtomType.TYPE_RAGDOLL_MOTOR,
                m_isEnabled = false,
                m_target_bRca = new Havok.Matrix3x3 { M11 = 1f, M22 = 1f, M33 = 1f }
            };
            atom.m_motors[0] = CreateDefaultMotor();
            atom.m_motors[1] = CreateDefaultMotor();
            atom.m_motors[2] = CreateDefaultMotor();
            return atom;
        }

        return new hkpRagdollConstraintData
        {
            m_userData = 0,
            m_atoms = new hkpRagdollConstraintData.Atoms
            {
                m_transforms = new hkpSetLocalTransformsConstraintAtom
                {
                    m_type = hkpConstraintAtom.AtomType.TYPE_SET_LOCAL_TRANSFORMS,
                    m_transformA = Matrix4x4.Identity,
                    m_transformB = transformB
                },
                m_setupStabilization = new hkpSetupStabilizationAtom
                {
                    m_type = hkpConstraintAtom.AtomType.TYPE_SETUP_STABILIZATION,
                    m_enabled = true,
                    m_maxLinImpulse = 3.40282e+38f,
                    m_maxAngImpulse = 3.40282e+38f,
                    m_maxAngle = 1.84467e+19f
                },
                m_ragdollMotors = CreateDefaultMotorsAtom(),
                m_angFriction = new hkpAngFrictionConstraintAtom
                {
                    m_type = hkpConstraintAtom.AtomType.TYPE_ANG_FRICTION,
                    m_isEnabled = 1,
                    m_firstFrictionAxis = 0,
                    m_numFrictionAxes = 3,
                    m_maxFrictionTorque = 1.0f
                },
                m_twistLimit = new hkpTwistLimitConstraintAtom
                {
                    m_type = hkpConstraintAtom.AtomType.TYPE_TWIST_LIMIT,
                    m_isEnabled = 1,
                    m_twistAxis = 0,
                    m_refAxis = 1,
                    m_minAngle = -0.25f,
                    m_maxAngle = 0.25f,
                    m_angularLimitsTauFactor = 0.8f,
                    m_angularLimitsDampFactor = 1.0f
                },
                m_coneLimit = new hkpConeLimitConstraintAtom
                {
                    m_type = hkpConstraintAtom.AtomType.TYPE_CONE_LIMIT,
                    m_isEnabled = 1,
                    m_twistAxisInA = 0,
                    m_refAxisInB = 0,
                    m_angleMeasurementMode = hkpConeLimitConstraintAtom.MeasurementMode.ZERO_WHEN_VECTORS_ALIGNED,
                    m_memOffsetToAngleOffset = 160,
                    m_minAngle = -100.0f,
                    m_maxAngle = 0.70f,
                    m_angularLimitsTauFactor = 0.8f,
                    m_angularLimitsDampFactor = 1.0f
                },
                m_planesLimit = new hkpConeLimitConstraintAtom
                {
                    m_type = hkpConstraintAtom.AtomType.TYPE_CONE_LIMIT,
                    m_isEnabled = 1,
                    m_twistAxisInA = 0,
                    m_refAxisInB = 1,
                    m_angleMeasurementMode = hkpConeLimitConstraintAtom.MeasurementMode.ZERO_WHEN_VECTORS_PERPENDICULAR,
                    m_memOffsetToAngleOffset = 0,
                    m_minAngle = -0.35f,
                    m_maxAngle = 0.35f,
                    m_angularLimitsTauFactor = 0.8f,
                    m_angularLimitsDampFactor = 1.0f
                },
                m_ballSocket = new hkpBallSocketConstraintAtom
                {
                    m_type = hkpConstraintAtom.AtomType.TYPE_BALL_SOCKET,
                    m_solvingMethod = hkpConstraintAtom.SolvingMethod.METHOD_STABILIZED,
                    m_bodiesToNotify = 0,
                    m_velocityStabilizationFactor = new hkUFloat8 { m_value = 48 },
                    m_enableLinearImpulseLimit = false,
                    m_breachImpulse = 3.40282e+38f,
                    m_inertiaStabilizationFactor = 0f
                }
            }
        };
    }

    private static hkaSkeletonMapper BuildSkeletonMapper(
        hkaSkeleton skelA,
        hkaSkeleton skelB,
        IReadOnlyList<int> ragToAnim,
        bool forwardAnimToRag)
    {
        var data = new hkaSkeletonMapperData
        {
            m_skeletonA = skelA,
            m_skeletonB = skelB,
            m_keepUnmappedLocal = true,
            m_mappingType = hkaSkeletonMapperData.MappingType.HK_RAGDOLL_MAPPING,
            m_extractedMotionMapping = new hkQsTransform
            {
                m_translation = Vector4.Zero,
                m_rotation = Quaternion.Identity,
                m_scale = Vector4.One
            }
        };

        var mappedAnimSet = new HashSet<int>();
        for (int r = 0; r < ragToAnim.Count; r++)
        {
            int a = ragToAnim[r];
            mappedAnimSet.Add(a);
            data.m_simpleMappings.Add(new hkaSkeletonMapperData.SimpleMapping
            {
                m_boneA = (short)(forwardAnimToRag ? a : r),
                m_boneB = (short)(forwardAnimToRag ? r : a),
                m_aFromBTransform = new hkQsTransform
                {
                    m_translation = Vector4.Zero,
                    m_rotation = Quaternion.Identity,
                    m_scale = Vector4.One
                }
            });
        }

        if (!forwardAnimToRag)
        {
            for (int a = 0; a < skelB.m_bones.Count; a++)
            {
                if (!mappedAnimSet.Contains(a))
                    data.m_unmappedBones.Add((short)a);
            }
        }

        return new hkaSkeletonMapper { m_mapping = data };
    }

    private static hkaSkeleton CloneSkeletonAsMaster(hkaSkeleton src)
    {
        var dst = new hkaSkeleton
        {
            m_name = "Master",
            m_parentIndices = new List<short>(src.m_parentIndices),
            m_referenceFloats = new List<float>(src.m_referenceFloats),
            m_floatSlots = new List<string>(src.m_floatSlots)
        };

        foreach (var b in src.m_bones)
        {
            dst.m_bones.Add(new hkaBone { m_name = b.m_name, m_lockTranslation = b.m_lockTranslation });
        }

        foreach (var rp in src.m_referencePose)
        {
            dst.m_referencePose.Add(new hkQsTransform
            {
                m_translation = rp.m_translation,
                m_rotation = rp.m_rotation,
                m_scale = rp.m_scale
            });
        }

        foreach (var part in src.m_partitions)
        {
            dst.m_partitions.Add(new hkaSkeleton.Partition
            {
                m_name = part.m_name,
                m_startBoneIndex = part.m_startBoneIndex,
                m_numBones = part.m_numBones
            });
        }

        return dst;
    }

    private static hkaSkeleton BuildSkeletonFromFlverNodes(FLVER2 flver)
    {
        var skel = new hkaSkeleton { m_name = "Master" };
        if (flver?.Nodes != null && flver.Nodes.Count > 0)
        {
            for (int i = 0; i < flver.Nodes.Count; i++)
            {
                var n = flver.Nodes[i];
                var q = NormalizeOrIdentity(Quaternion.CreateFromYawPitchRoll(n.Rotation.Y, n.Rotation.X, n.Rotation.Z));
                skel.m_bones.Add(new hkaBone { m_name = string.IsNullOrWhiteSpace(n.Name) ? $"Bone_{i}" : n.Name });
                skel.m_parentIndices.Add(n.ParentIndex);
                skel.m_referencePose.Add(new hkQsTransform
                {
                    m_translation = new Vector4(n.Translation, 0f),
                    m_rotation = q,
                    m_scale = new Vector4(n.Scale == Vector3.Zero ? Vector3.One : n.Scale, 0f)
                });
            }
            return skel;
        }

        throw new InvalidDataException("Ragdoll generation requires a skeleton.hkx or a FLVER with a node hierarchy.");
    }

    private static void ComputeModelSpaceBoneTransforms(hkaSkeleton skel, Vector3[] modelPos, Quaternion[] modelRot)
    {
        var modelScale = new Vector3[skel.m_bones.Count];
        foreach (int idx in ERCharacterHavokValidator.ParentFirstOrder(skel))
        {
            var pose = skel.m_referencePose[idx];
            var localPos = new Vector3(pose.m_translation.X, pose.m_translation.Y, pose.m_translation.Z);
            var localRot = NormalizeOrIdentity(pose.m_rotation);
            var localScale = new Vector3(pose.m_scale.X, pose.m_scale.Y, pose.m_scale.Z);
            int parent = skel.m_parentIndices[idx];
            if (parent >= 0)
            {
                modelScale[idx] = modelScale[parent] * localScale;
                modelPos[idx] = modelPos[parent] + Vector3.Transform(modelScale[parent] * localPos, modelRot[parent]);
                modelRot[idx] = NormalizeOrIdentity(modelRot[parent] * localRot);
            }
            else
            {
                modelScale[idx] = localScale;
                modelPos[idx] = localPos;
                modelRot[idx] = localRot;
            }
        }
    }

    private static (float[] Radii, int[] VertCounts) EstimatePerBoneInfluence(
        FLVER2 flver,
        hkaSkeleton skel,
        Vector3[] boneModelPos,
        ERCharacterBodyMetrics metrics)
    {
        int boneCount = skel.m_bones.Count;
        var radii = new float[boneCount];
        var counts = new int[boneCount];
        if (flver?.Meshes == null || boneCount == 0)
            return (radii, counts);

        var nameToSkelIdx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < boneCount; i++)
        {
            var name = skel.m_bones[i].m_name;
            if (!string.IsNullOrWhiteSpace(name) && !nameToSkelIdx.ContainsKey(name))
                nameToSkelIdx[name] = i;
        }

        var nodeToSkelIdx = new int[flver.Nodes.Count];
        for (int n = 0; n < flver.Nodes.Count; n++)
        {
            var nName = flver.Nodes[n].Name;
            if (!string.IsNullOrWhiteSpace(nName) && nameToSkelIdx.TryGetValue(nName, out int mapped))
                nodeToSkelIdx[n] = mapped;
            else
                nodeToSkelIdx[n] = n < boneCount ? n : -1;
        }

        var distSum = new float[boneCount];
        foreach (var (nodeIdx, position) in ModelSpaceVertices(flver))
        {
            if (nodeIdx < 0 || nodeIdx >= nodeToSkelIdx.Length)
                continue;
            int bIdx = nodeToSkelIdx[nodeIdx];
            if (bIdx < 0 || bIdx >= boneCount)
                continue;

            distSum[bIdx] += Vector3.Distance(position, boneModelPos[bIdx]);
            counts[bIdx]++;
        }

        float fallbackRadius = Math.Clamp(metrics.HitRadius * 0.45f, 0.15f, 0.75f);
        for (int i = 0; i < boneCount; i++)
        {
            radii[i] = counts[i] > 0
                ? Math.Clamp((distSum[i] / counts[i]) * 0.65f, 0.10f, 1.25f)
                : fallbackRadius;
        }

        return (radii, counts);
    }

    private static List<int> SelectRagdollBones(hkaSkeleton skel, Vector3[] modelPos, int[] vertCounts)
    {
        int boneCount = skel.m_bones.Count;
        var selected = new List<int>();
        var selectedSet = new HashSet<int>();

        bool IsStructuralBone(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;
            var lower = name.ToLowerInvariant();
            if (lower.Contains("target") || lower.Contains("twist") || lower.Contains("helper") || lower.Contains("finger") || lower.Contains("toe"))
                return false;
            return PreferredBoneTokens.Any(tok => lower.Contains(tok, StringComparison.Ordinal));
        }

        // Choose root: prefer Pelvis, else Root, else first structural bone, else bone 0
        int rootIdx = -1;
        for (int i = 0; i < boneCount; i++)
        {
            var n = skel.m_bones[i].m_name ?? "";
            if (n.Equals("Pelvis", StringComparison.OrdinalIgnoreCase))
            {
                rootIdx = i;
                break;
            }
        }
        if (rootIdx < 0)
        {
            for (int i = 0; i < boneCount; i++)
            {
                var n = skel.m_bones[i].m_name ?? "";
                if (n.Equals("Root", StringComparison.OrdinalIgnoreCase))
                {
                    rootIdx = i;
                    break;
                }
            }
        }
        if (rootIdx < 0)
        {
            rootIdx = Enumerable.Range(0, boneCount)
                .OrderByDescending(i => IsStructuralBone(skel.m_bones[i].m_name) ? 1 : 0)
                .ThenByDescending(i => vertCounts[i])
                .First();
        }

        selected.Add(rootIdx);
        selectedSet.Add(rootIdx);

        // Next prefer structural torso/limb bones, excluding IK targets and Master
        foreach (int i in Enumerable.Range(0, boneCount))
        {
            if (selected.Count >= MaxRagdollBones)
                break;
            if (selectedSet.Contains(i))
                continue;
            var name = skel.m_bones[i].m_name ?? "";
            if (name.Equals("Master", StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsStructuralBone(name))
            {
                selected.Add(i);
                selectedSet.Add(i);
            }
        }

        // Fill remaining slots up to MinRagdollBones with highest-vertex bones (supports non-standard boss rigs)
        if (selected.Count < MinRagdollBones)
        {
            foreach (int i in Enumerable.Range(0, boneCount)
                .OrderByDescending(i => vertCounts[i])
                .ThenByDescending(i => modelPos[i].LengthSquared()))
            {
                if (selected.Count >= Math.Min(MaxRagdollBones, boneCount))
                    break;
                if (selectedSet.Contains(i))
                    continue;
                var name = skel.m_bones[i].m_name ?? "";
                if (name.Equals("Master", StringComparison.OrdinalIgnoreCase) && boneCount > 1)
                    continue;
                selected.Add(i);
                selectedSet.Add(i);
            }
        }

        // Sort topologically so every parent precedes its children in the ragdoll skeleton
        var depth = new int[boneCount];
        for (int i = 0; i < boneCount; i++)
        {
            int d = 0;
            int cur = i;
            var guard = 0;
            while (cur >= 0 && cur < boneCount && guard++ < boneCount)
            {
                int p = skel.m_parentIndices[cur];
                if (p < 0 || p == cur) break;
                d++;
                cur = p;
            }
            depth[i] = d;
        }

        var ordered = new List<int> { rootIdx };
        ordered.AddRange(selected.Where(i => i != rootIdx).OrderBy(i => depth[i]).ThenBy(i => i));
        return ordered;
    }

    private static Quaternion NormalizeOrIdentity(Quaternion q)
    {
        float lenSq = q.LengthSquared();
        return lenSq > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }
}
