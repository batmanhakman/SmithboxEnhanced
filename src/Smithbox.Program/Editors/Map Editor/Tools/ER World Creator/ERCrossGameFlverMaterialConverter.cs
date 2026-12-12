using Andre.IO.VFS;
using Havok;
using Havok.Files;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Editors.MaterialEditor;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed class ERAssetPortResult
{
    public bool Success { get; set; }
    public string TargetAegId { get; set; } = "";
    public string GeomBndVfsPath { get; set; } = "";
    public string TextureVfsPath { get; set; } = "";
    public string GeomHkxHiVfsPath { get; set; } = "";
    public string GeomHkxLoVfsPath { get; set; } = "";
    public int ConvertedMeshCount { get; set; }
    public int RemappedMaterialCount { get; set; }
    public int RepackedTextureCount { get; set; }
    public int CollisionTriangleCount { get; set; }
    public List<string> Notes { get; } = new();
    public List<string> Warnings { get; } = new();
    public string Error { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>
/// Milestone 5 (M5.2 / M5.3 / M5.4): Converts Dark Souls 3, Sekiro & Nightreign FLVER2 models to Elden Ring
/// FLVER2 (0x2001A + SkeletonSet + normalized skinning/bounds), remaps DS3 .mtd / NR .matbin materials
/// to ER .matbin presets, repacks textures into ER TPF/TEXBND (DCX_DFLT), and wraps static props/map pieces
/// as collision-ready Elden Ring AEG assets (.geombnd.dcx + _h/_l.geomhkxbnd.dcx).
/// </summary>
public static class ERCrossGameFlverMaterialConverter
{
    public const string ErChrMatbinStandard = @"N:\GR\data\Material\mtd\Chr\matxml\C[ARSN].matxml";
    public const string ErChrMatbinAlpha = @"N:\GR\data\Material\mtd\Chr\matxml\C[ARSN]_al.matxml";
    public const string ErChrMatbinEmissive = @"N:\GR\data\Material\mtd\Chr\matxml\C[ARSN]_em.matxml";
    public const string ErChrMatbinEmissiveAlpha = @"N:\GR\data\Material\mtd\Chr\matxml\C[ARSN]_em_al.matxml";
    public const string ErChrMatbinAmsnStandard = @"N:\GR\data\Material\mtd\Chr_Base\matxml\C[AMSN].matxml";
    public const string ErChrMatbinAmsnEdgeAlpha = @"N:\GR\data\Material\mtd\Chr_Base\matxml\C[AMSN]_e.matxml";
    public const string ErChrMatbinAmsnGlow = @"N:\GR\data\Material\mtd\Chr_Base\matxml\C[AMSN]_Glow[Int].matxml";
    public const string ErMapMatbinStone = @"N:\GR\data\Material\mtd\Map_m10_00\matxml\m10_00_067.matxml";
    public const string ErMapMatbinDarkStone = @"N:\GR\data\Material\mtd\Map_m10_00\matxml\m10_00_206.matxml";
    public const string ErMapMatbinGrass = @"N:\GR\data\Material\mtd\Map_m60_00\matxml\AEG100_017.matxml";

    public static FLVER2 ConvertFlverToEldenRing(
        FLVER2 source,
        ERPortSourceGame sourceGame,
        bool isSkinnedCharacter,
        out List<string> notes)
    {
        ArgumentNullException.ThrowIfNull(source);
        notes = new List<string>();

        int origVer = source.Header.Version;
        source.Header.Version = ERWorldCreatorConstants.ErFlverVersion;
        source.Header.Unicode = true;
        if (source.Header.Unk68 == 0)
            source.Header.Unk68 = 4;
        source.Header.Unk5D = 2;
        var nodeWorlds = GetNodeWorldTransforms(source);
        RepairChildLinks(source.Nodes, notes);

        if (origVer != ERWorldCreatorConstants.ErFlverVersion)
            notes.Add($"Upgraded FLVER2 version 0x{origVer:X} -> 0x{ERWorldCreatorConstants.ErFlverVersion:X}.");

        // Build/repair SkeletonSet required by ER 0x2001A FLVER2
        if (source.Skeletons == null
            || (source.Nodes.Count > 0 && source.Skeletons.BaseSkeleton.Count == 0))
        {
            source.Skeletons = BuildSkeletonSetFromNodes(source.Nodes);
            notes.Add($"Generated FLVER2.SkeletonSet ({source.Skeletons.BaseSkeleton.Count} bones) from Nodes.");
        }

        // Sanitize GXLists & Material.GXIndex references
        if (sourceGame is ERPortSourceGame.DS3 or ERPortSourceGame.Sekiro)
        {
            source.GXLists.Clear();
            if (isSkinnedCharacter)
            {
                source.GXLists.Add(CreateStandardErChrGxList());
                foreach (var mat in source.Materials)
                    mat.GXIndex = 0;
                notes.Add($"Replaced {sourceGame} GXLists with ER GX00 (unk04=102) and assigned Material.GXIndex = 0.");
            }
            else
            {
                foreach (var mat in source.Materials)
                    mat.GXIndex = -1;
                notes.Add($"Cleared {sourceGame} GXLists and reset Material.GXIndex = -1 for ER MATBIN compatibility.");
            }
        }
        else
        {
            if (isSkinnedCharacter && source.GXLists.Count == 0)
                source.GXLists.Add(CreateStandardErChrGxList());

            foreach (var mat in source.Materials)
            {
                if (isSkinnedCharacter && (mat.GXIndex < 0 || mat.GXIndex >= source.GXLists.Count))
                    mat.GXIndex = 0;
                else if (mat.GXIndex >= source.GXLists.Count)
                    mat.GXIndex = -1;
            }
        }

        // Recompute bounding boxes & sanitize skinned vertex weights / bone indices
        Vector3 globalMin = new(float.MaxValue);
        Vector3 globalMax = new(float.MinValue);
        bool hasAnyVert = false;
        int clampedWeights = 0;
        var weightedBoneIndices = new HashSet<int>();

        for (int mIdx = 0; mIdx < source.Meshes.Count; mIdx++)
        {
            var mesh = source.Meshes[mIdx];
            // FLVER2.Dynamic is authoritative. Rigid meshes can share layouts with skinned ones.
            bool meshIsSkinned = mesh.UseBoneWeights;
            if (mesh.NodeIndex >= source.Nodes.Count || mesh.NodeIndex < -1)
                throw new InvalidDataException($"Mesh[{mIdx}] references missing node {mesh.NodeIndex}.");

            if (mesh.VertexBuffers.Any(vb => (uint)vb.LayoutIndex >= (uint)source.BufferLayouts.Count))
                throw new InvalidDataException($"Mesh[{mIdx}] has an invalid vertex layout reference.");
            foreach (var face in mesh.FaceSets)
            {
                bool allowRestart = face.TriangleStrip && mesh.Vertices.Count < ushort.MaxValue;
                if ((!face.TriangleStrip && face.Indices.Count % 3 != 0) ||
                    face.Indices.Any(i => (uint)i >= (uint)mesh.Vertices.Count && !(allowRestart && i == ushort.MaxValue)))
                    throw new InvalidDataException($"Mesh[{mIdx}] has invalid triangle indices.");
            }

            bool normalW = UsesNormalW(source, mesh);
            if (meshIsSkinned)
            {
                var semantics = mesh.VertexBuffers.SelectMany(b => source.BufferLayouts[b.LayoutIndex])
                    .Select(m => m.Semantic).ToHashSet();
                if (!semantics.Contains(FLVER.LayoutSemantic.BoneIndices) ||
                    !semantics.Contains(FLVER.LayoutSemantic.BoneWeights) || nodeWorlds.Length == 0)
                    throw new InvalidDataException($"Mesh[{mIdx}] needs bones and both skinning streams.");
                if (!isSkinnedCharacter)
                    notes.Add($"Mesh[{mIdx}] exported as a static prop in its bind pose.");
            }

            int maxBoneIndex = Math.Max(0, source.Nodes.Count - 1);
            bool hasLocalBoneIndices = (meshIsSkinned || normalW) && mesh.BoneIndices.Count > 0;
            int maxResolvedBoneIndex = 0;

            Vector3 meshMin = new(float.MaxValue);
            Vector3 meshMax = new(float.MinValue);

            foreach (var v in mesh.Vertices)
            {
                var position = v.Position;
                if (!meshIsSkinned)
                {
                    int node = normalW ? v.NormalW : mesh.NodeIndex;
                    if (hasLocalBoneIndices && (uint)node < (uint)mesh.BoneIndices.Count)
                        node = mesh.BoneIndices[node];
                    if (normalW)
                    {
                        if (node is < 0 or > 255 || (nodeWorlds.Length > 0 && node >= nodeWorlds.Length))
                            throw new InvalidDataException($"Mesh[{mIdx}] rigid node {node} cannot be addressed by NormalW.");
                        v.NormalW = node;
                    }
                    // Rigid positions stay node-relative in FLVER. Bounds, like collision, are in model space.
                    if ((uint)node < (uint)nodeWorlds.Length)
                        position = Vector3.Transform(position, nodeWorlds[node]);
                }
                if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                    throw new InvalidDataException($"Mesh[{mIdx}] has non-finite vertex coordinates or node transforms.");
                hasAnyVert = true;
                meshMin = Vector3.Min(meshMin, position);
                meshMax = Vector3.Max(meshMax, position);
                globalMin = Vector3.Min(globalMin, position);
                globalMax = Vector3.Max(globalMax, position);

                if (meshIsSkinned && source.Nodes.Count > 0)
                {
                    var bi = v.BoneIndices;
                    var bw = v.BoneWeights;
                    double sum = 0;
                    bool modified = false;

                    for (int k = 0; k < 4; k++)
                    {
                        if (hasLocalBoneIndices)
                        {
                            int localIdx = bi[k];
                            int globalIdx = localIdx >= 0 && localIdx < mesh.BoneIndices.Count
                                ? mesh.BoneIndices[localIdx]
                                : -1;
                            if (globalIdx >= 0 && globalIdx <= maxBoneIndex)
                            {
                                if (bi[k] != globalIdx)
                                {
                                    bi[k] = globalIdx;
                                    modified = true;
                                }
                            }
                            else
                            {
                                bi[k] = 0;
                                bw[k] = 0f;
                                modified = true;
                            }
                        }
                        else if (bi[k] < 0 || bi[k] > maxBoneIndex)
                        {
                            bi[k] = 0;
                            bw[k] = 0f;
                            modified = true;
                        }
                        if (!float.IsFinite(bw[k]) || bw[k] <= 0f)
                        {
                            modified |= bi[k] != 0 || bw[k] != 0;
                            bi[k] = 0;
                            bw[k] = 0f;
                        }
                        sum += bw[k];
                    }

                    if (sum <= 1e-5f)
                    {
                        bi[0] = hasLocalBoneIndices && (uint)mesh.BoneIndices[0] < (uint)nodeWorlds.Length
                            ? mesh.BoneIndices[0] : Math.Max(0, mesh.NodeIndex);
                        bw[0] = 1.0f;
                        bw[1] = bw[2] = bw[3] = 0f;
                        modified = true;
                    }
                    else if (Math.Abs(sum - 1.0) > 1e-6)
                    {
                        float inv = (float)(1.0 / sum);
                        bw[0] *= inv;
                        bw[1] *= inv;
                        bw[2] *= inv;
                        bw[3] *= inv;
                        modified = true;
                    }

                    for (int k = 0; k < 4; k++)
                    {
                        if (bw[k] > 0f)
                        {
                            weightedBoneIndices.Add(bi[k]);
                            if (bi[k] > maxResolvedBoneIndex)
                                maxResolvedBoneIndex = bi[k];
                        }
                    }

                    if (modified)
                    {
                        v.BoneIndices = bi;
                        v.BoneWeights = bw;
                        clampedWeights++;
                    }
                }
            }

            if (hasLocalBoneIndices)
            {
                mesh.BoneIndices.Clear();
                notes.Add($"Mesh[{mIdx}]: remapped vertex bone indices to global FLVER2.Nodes.");
            }

            if (maxResolvedBoneIndex > 255)
            {
                UpgradeBoneIndicesLayoutToUShort4(source, mesh);
                notes.Add($"Mesh[{mIdx}]: upgraded BoneIndices layout -> UShort4 (max bone {maxResolvedBoneIndex}).");
            }

            if (mesh.Vertices.Count == 0)
            {
                meshMin = Vector3.Zero;
                meshMax = Vector3.Zero;
            }

            mesh.BoundingBox ??= new FLVER2.Mesh.BoundingBoxes();
            // Match ERCustomShapeBuilder's ER Unk5D=2 oriented bounds, including for AEG assets.
            mesh.BoundingBox.Min = mesh.Vertices.Count == 0
                ? Vector3.Zero : Vector3.Max((meshMax - meshMin) * 0.5f, new Vector3(0.05f));
            mesh.BoundingBox.Max = Vector3.Zero;
            mesh.BoundingBox.Unk = (meshMin + meshMax) * 0.5f;
        }

        if (!hasAnyVert)
        {
            globalMin = Vector3.Zero;
            globalMax = Vector3.Zero;
        }

        source.Header.BoundingBoxMin = globalMin;
        source.Header.BoundingBoxMax = globalMax;

        if (isSkinnedCharacter)
        {
            PopulateErCharacterNodeFlags(source, weightedBoneIndices);
            EnsureCharacterVertexColorLayouts(source);
        }

        if (clampedWeights > 0)
            notes.Add($"Normalized bone weights/indices on {clampedWeights} vertices.");

        return source;
    }

    public static int RemapMaterialsToEldenRing(
        FLVER2 flver,
        ERPortSourceGame sourceGame,
        bool isCharacter,
        MaterialBank erMaterialBank = null,
        List<string> notes = null,
        Func<string, MATBIN> sourceMatbinLookup = null)
    {
        ArgumentNullException.ThrowIfNull(flver);

        int remapped = 0;
        for (int i = 0; i < flver.Materials.Count; i++)
        {
            var mat = flver.Materials[i];
            mat.Index = i;
            string origMtd = mat.MTD ?? "";

            if (sourceMatbinLookup != null)
            {
                InlineMissingTexturePathsFromMatbin(mat, origMtd, sourceMatbinLookup);
            }

            string targetMatbin = ResolveTargetMatbin(origMtd, sourceGame, isCharacter, erMaterialBank, mat.Name);

            // If porting a character material with an actual non-dummy emissive texture, upgrade standard/alpha C[AMSN] to C[AMSN]_Glow[Int]
            if (isCharacter && HasRealEmissiveTexture(mat))
            {
                if (string.Equals(targetMatbin, ErChrMatbinAmsnStandard, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(targetMatbin, ErChrMatbinAmsnEdgeAlpha, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(targetMatbin, ErChrMatbinStandard, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(targetMatbin, ErChrMatbinAlpha, StringComparison.OrdinalIgnoreCase))
                {
                    targetMatbin = ResolveValidatedErChrMatbin(ErChrMatbinAmsnGlow, erMaterialBank, targetMatbin);
                }
            }

            var target = FindErMatbin(erMaterialBank, targetMatbin);
            if (target == null && erMaterialBank?.MATBINs.IsEmpty == false)
                throw new InvalidDataException($"No ER MATBIN for '{Path.GetFileName(targetMatbin)}' (material '{mat.Name}'). Load the ER material bank.");
            if (target == null && sourceGame == ERPortSourceGame.Nightreign)
                notes?.Add($"ER material bank unavailable; verify '{targetMatbin}' before playtesting.");

            bool matChanged = !string.Equals(origMtd, targetMatbin, StringComparison.OrdinalIgnoreCase);
            if (matChanged)
            {
                mat.MTD = targetMatbin;
                remapped++;
                notes?.Add($"Material '{mat.Name}': {Path.GetFileName(origMtd)} -> {Path.GetFileName(targetMatbin)}");
            }

            bool usesAmsn = isCharacter && targetMatbin.Contains("C[AMSN]", StringComparison.OrdinalIgnoreCase);
            bool usesAmsnGlow = usesAmsn && targetMatbin.Contains("Glow", StringComparison.OrdinalIgnoreCase);

            // Remap DS3 / changed-material texture slot ParamNames to ER shader texture slots;
            // preserve existing valid Nightreign MATBIN sampler ParamNames when the MATBIN path is unchanged.
            if (sourceGame != ERPortSourceGame.Nightreign || matChanged || target != null)
            {
                var bestBySlot = new Dictionary<string, (FLVER2.Texture Tex, int Score)>(StringComparer.OrdinalIgnoreCase);
                var slotOrder = new List<string>();

                foreach (var tex in mat.Textures)
                {
                    if (!string.IsNullOrEmpty(tex.Path))
                        tex.Path = NormalizeTexturePathForEr(tex.Path, isCharacter);

                    // Drop unsupported DS3 displacement/dummy textures unless real
                    if (string.Equals(tex.ParamName, "g_DisplacementTexture", StringComparison.OrdinalIgnoreCase)
                        && (usesAmsn || IsDummyOrEmptyTexturePath(tex.Path)))
                    {
                        continue;
                    }

                    // C[AMSN] shader bundles do not use g_BloodMaskTexture or g_EmissiveTexture (unless Glow[Int])
                    if (usesAmsn)
                    {
                        var plLower = (tex.ParamName ?? "").ToLowerInvariant();
                        var tlLower = (tex.Path ?? "").ToLowerInvariant();
                        if (plLower.Contains("blood") || tlLower.Contains("dummy"))
                            continue;
                        if (!usesAmsnGlow && (plLower.Contains("emissive") || tlLower.EndsWith("_e.tif", StringComparison.Ordinal)))
                            continue;
                    }

                    string remappedParam = RemapTextureSlotName(tex.ParamName, tex.Path, isCharacter, targetMatbin);
                    if (target?.Samplers.Count > 0)
                    {
                        var role = GetTextureRoleKey(tex.ParamName, tex.Path);
                        var slot = target.Samplers.FirstOrDefault(s => string.Equals(s.Type, tex.ParamName, StringComparison.OrdinalIgnoreCase))
                            ?? target.Samplers.FirstOrDefault(s => string.Equals(s.Type, remappedParam, StringComparison.OrdinalIgnoreCase))
                            ?? target.Samplers.FirstOrDefault(s => role != "" && GetTextureRoleKey(s.Type, s.Path) == role);
                        if (slot == null)
                        {
                            notes?.Add($"Material '{mat.Name}' dropped '{tex.ParamName}' ({tex.Path}): no ER sampler.");
                            continue;
                        }
                        remappedParam = slot.Type;
                    }
                    if (string.IsNullOrEmpty(remappedParam))
                    {
                        notes?.Add($"Material '{mat.Name}' dropped unsupported '{tex.ParamName}' ({tex.Path}).");
                        continue;
                    }
                    tex.ParamName = remappedParam;
                    int score = ScoreTextureCandidate(tex.Path, tex.ParamName);

                    if (!bestBySlot.TryGetValue(remappedParam, out var existing))
                    {
                        bestBySlot[remappedParam] = (tex, score);
                        slotOrder.Add(remappedParam);
                    }
                    else if (score > existing.Score)
                    {
                        bestBySlot[remappedParam] = (tex, score);
                    }
                }

                mat.Textures.Clear();
                foreach (var key in slotOrder)
                {
                    mat.Textures.Add(bestBySlot[key].Tex);
                }
            }
            else
            {
                foreach (var tex in mat.Textures)
                {
                    if (!string.IsNullOrWhiteSpace(tex.Path))
                        tex.Path = NormalizeTexturePathForEr(tex.Path, isCharacter);
                }
            }
        }

        return remapped;
    }

    public static string ResolveTargetMatbin(
        string sourceMtdOrMatbin,
        ERPortSourceGame sourceGame,
        bool isCharacter,
        MaterialBank erMaterialBank = null,
        string materialName = null)
    {
        var lower = (sourceMtdOrMatbin ?? "").ToLowerInvariant();
        var fileName = Path.GetFileName(lower.Replace('\\', '/'));
        bool bankHasMatbins = erMaterialBank != null && !erMaterialBank.MATBINs.IsEmpty;

        if (sourceGame == ERPortSourceGame.Nightreign
            && (lower.EndsWith(".matxml", StringComparison.OrdinalIgnoreCase)
                || lower.EndsWith(".matbin", StringComparison.OrdinalIgnoreCase)))
        {
            // Keep exact path when ER MaterialBank isn't loaded yet, or when ER contains a matching matbin stem
            if (!bankHasMatbins)
                return sourceMtdOrMatbin;

            if (FindErMatbin(erMaterialBank, fileName) != null)
                return sourceMtdOrMatbin;
        }

        if (isCharacter)
        {
            var stemLower = Path.GetFileNameWithoutExtension(fileName);
            var matLower = (materialName ?? "").ToLowerInvariant();
            bool hasAlpha = ContainsCharacterAlphaHint(stemLower) || ContainsCharacterAlphaHint(matLower);
            bool hasEmissive = stemLower.Contains("_em") || stemLower.Contains("emissive") || stemLower.Contains("glow")
                || matLower.Contains("emissive") || matLower.Contains("glow");

            // Use C[AMSN] shader family (present in ER shaderbdle.shaderbdlebnd.dcx & _[rt])
            // instead of C[ARSN] whose legacy GXFlver_ColDifSpcBump*_Bloody.spx shaders do not exist in ER.
            string preferred = hasEmissive
                ? ErChrMatbinAmsnGlow
                : (hasAlpha ? ErChrMatbinAmsnEdgeAlpha : ErChrMatbinAmsnStandard);

            if (!bankHasMatbins)
                return preferred;

            if (FindErMatbin(erMaterialBank, preferred) != null)
                return preferred;

            foreach (var fallback in new[] { ErChrMatbinAmsnStandard, ErChrMatbinAmsnEdgeAlpha, ErChrMatbinAmsnGlow })
            {
                if (FindErMatbin(erMaterialBank, fallback) != null)
                    return fallback;
            }

            var anyChrKey = erMaterialBank.MATBINs.Values
                .SelectMany(w => w.FileOrder)
                .FirstOrDefault(k => Path.GetFileNameWithoutExtension(k.Replace('\\', '/')).StartsWith("C[AMSN]", StringComparison.OrdinalIgnoreCase))
                ?? erMaterialBank.MATBINs.Values
                    .SelectMany(w => w.FileOrder)
                    .FirstOrDefault(k => Path.GetFileNameWithoutExtension(k.Replace('\\', '/')).StartsWith("C[", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(anyChrKey))
            {
                var stem = Path.GetFileNameWithoutExtension(anyChrKey.Replace('\\', '/'));
                return $@"N:\GR\data\Material\mtd\Chr_Base\matxml\{stem}.matxml";
            }

            return preferred;
        }

        var mapPreset = lower.Contains("grass") || lower.Contains("foliage") || lower.Contains("leaf") || lower.Contains("tree")
            ? ErMapMatbinGrass
            : lower.Contains("dark") || lower.Contains("iron") || lower.Contains("metal") || lower.Contains("steel")
                ? ErMapMatbinDarkStone : ErMapMatbinStone;
        return bankHasMatbins && FindErMatbin(erMaterialBank, mapPreset) == null ? ErMapMatbinStone : mapPreset;
    }

    private static MATBIN FindErMatbin(MaterialBank bank, string path) =>
        (bank?.FindReference(path)?.File as MATBINFileWrapper)?.MATBIN;

    public static string RemapTextureSlotName(string sourceParamName, string texturePath, bool isCharacter)
        => RemapTextureSlotName(sourceParamName, texturePath, isCharacter, targetMatbinPath: null);

    public static string RemapTextureSlotName(string sourceParamName, string texturePath, bool isCharacter, string targetMatbinPath)
    {
        var p = (sourceParamName ?? "").Trim();
        var pl = p.ToLowerInvariant();
        var tl = (texturePath ?? "").ToLowerInvariant();

        if (!isCharacter && !string.IsNullOrEmpty(targetMatbinPath))
        {
            // Same fallback slots as ERCustomShapeBuilder. Loaded MATBIN samplers take precedence.
            bool grass = targetMatbinPath == ErMapMatbinGrass;
            return GetTextureRoleKey(p, texturePath) switch
            {
                "albedo" => grass ? "M_AMSN_V__snp_Texture2D_2_AlbedoMap_0" : "M_AMSN__snp_Texture2D_0_AlbedoMap_0",
                "normal" => grass ? "M_AMSN_V__snp_Texture2D_1_NormalMap_0" : "M_AMSN__snp_Texture2D_1_NormalMap_0",
                "spec" when !grass => "M_AMSN__snp_Texture2D_2_MetallicMap_0",
                _ => ""
            };
        }

        bool useAmsnSamplers = isCharacter
            && !string.IsNullOrEmpty(targetMatbinPath)
            && targetMatbinPath.Contains("C[AMSN]", StringComparison.OrdinalIgnoreCase);

        if (useAmsnSamplers)
        {
            bool isGlow = targetMatbinPath.Contains("Glow", StringComparison.OrdinalIgnoreCase);
            if (pl.Contains("albedo") || pl.Contains("diffuse") || tl.EndsWith("_a.tif") || tl.EndsWith("_a.tga") || tl.EndsWith("_d.tif"))
                return isGlow ? "C_AMSN__Glow_Int__snp_Texture2D_2_AlbedoMap_0" : "C_AMSN__snp_Texture2D_2_AlbedoMap_0";

            if (pl.Contains("normal") || pl.Contains("bump") || tl.EndsWith("_n.tif") || tl.EndsWith("_n.tga"))
                return isGlow ? "C_AMSN__Glow_Int__snp_Texture2D_7_NormalMap_4" : "C_AMSN__snp_Texture2D_7_NormalMap_4";

            if (pl.Contains("metallic") || pl.Contains("specular") || pl.Contains("reflect") || tl.EndsWith("_r.tif") || tl.EndsWith("_m.tif") || tl.EndsWith("_s.tif"))
                return isGlow ? "C_AMSN__Glow_Int__snp_Texture2D_0_MetallicMap_0" : "C_AMSN__snp_Texture2D_0_MetallicMap_0";

            if (pl.Contains("emissive") || tl.EndsWith("_e.tif"))
                return "C_AMSN__Glow_Int__snp_Texture2D_1_EmissiveMap";

            return string.IsNullOrEmpty(p) ? "C_AMSN__snp_Texture2D_2_AlbedoMap_0" : p;
        }

        if (pl.Contains("albedo") || pl.Contains("diffuse") || tl.EndsWith("_a.tif") || tl.EndsWith("_a.tga") || tl.EndsWith("_d.tif"))
            return "g_DiffuseTexture";

        if (pl.Contains("normal") || pl.Contains("bump") || tl.EndsWith("_n.tif") || tl.EndsWith("_n.tga"))
            return "g_BumpmapTexture";

        if (pl.Contains("metallic") || pl.Contains("specular") || pl.Contains("reflect") || tl.EndsWith("_r.tif") || tl.EndsWith("_m.tif") || tl.EndsWith("_s.tif"))
            return "g_SpecularTexture";

        if (pl.Contains("emissive") || tl.EndsWith("_e.tif"))
            return "g_EmissiveTexture";

        if (pl.Contains("blood"))
            return "g_BloodMaskTexture";

        return string.IsNullOrEmpty(p) ? "g_DiffuseTexture" : p;
    }

    private static bool ContainsCharacterAlphaHint(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        return text.Contains("_a_", StringComparison.Ordinal)
            || text.EndsWith("_a", StringComparison.Ordinal)
            || text.Contains("_al", StringComparison.Ordinal)
            || text.Contains("alpha", StringComparison.Ordinal)
            || text.Contains("hair", StringComparison.Ordinal)
            || text.Contains("fur", StringComparison.Ordinal)
            || text.Contains("cloth", StringComparison.Ordinal)
            || text.Contains("grass", StringComparison.Ordinal)
            || text.Contains("leaf", StringComparison.Ordinal)
            || text.Contains("branch", StringComparison.Ordinal)
            || text.Contains("feather", StringComparison.Ordinal);
    }

    private static FLVER2.GXList CreateStandardErChrGxList()
    {
        // Standard ER GX00 parameter block observed across vanilla c2010/c3010/c4311/c4711/c5120
        var data = new byte[40];
        data[12] = 0xFF;
        data[13] = 0xFF;
        data[14] = 0xFF;
        data[15] = 0xFF;
        return [new FLVER2.GXItem("GX00", 102, data)];
    }

    public static HashSet<int> ExtractMaterialModelMasks(FLVER2 flver)
    {
        var masks = new HashSet<int>();
        if (flver?.Materials == null)
            return masks;

        foreach (var mat in flver.Materials)
        {
            var name = mat?.Name;
            if (!string.IsNullOrWhiteSpace(name) && name.Length >= 3 && name[0] == '#' && char.IsDigit(name[1]) && char.IsDigit(name[2]))
            {
                int mask = (name[1] - '0') * 10 + (name[2] - '0');
                if (mask >= 0 && mask < 32)
                    masks.Add(mask);
            }
        }

        return masks;
    }

    internal static bool UsesNormalW(FLVER2 model, FLVER2.Mesh mesh) =>
        !mesh.UseBoneWeights && mesh.VertexBuffers.SelectMany(b => model.BufferLayouts[b.LayoutIndex])
            .Any(m => m.Semantic == FLVER.LayoutSemantic.Normal &&
                m.Type is FLVER.LayoutType.UByte4 or FLVER.LayoutType.Byte4E or FLVER.LayoutType.Color);

    internal static Matrix4x4[] GetNodeWorldTransforms(FLVER2 model)
    {
        var nodes = model.Nodes;
        if (nodes.Count > short.MaxValue)
            throw new InvalidDataException($"FLVER skeleton has too many nodes ({nodes.Count}).");

        var worlds = new Matrix4x4[nodes.Count];
        var status = new byte[nodes.Count];
        var path = new Stack<int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            int node = i;
            while (node != -1)
            {
                if ((uint)node >= (uint)nodes.Count)
                    throw new InvalidDataException($"Node {i} has an invalid ancestor {node}.");
                if (status[node] == 2)
                    break;
                if (status[node] == 1)
                    throw new InvalidDataException($"Cycle in FLVER hierarchy at node {node}.");
                status[node] = 1;
                path.Push(node);
                node = nodes[node].ParentIndex;
            }
            var world = node < 0 ? Matrix4x4.Identity : worlds[node];
            while (path.TryPop(out int index))
            {
                world = nodes[index].ComputeLocalTransform() * world;
                worlds[index] = world;
                status[index] = 2;
            }
        }
        return worlds;
    }

    private static void RepairChildLinks(List<FLVER.Node> nodes, List<string> notes)
    {
        var children = Enumerable.Range(0, nodes.Count).ToLookup(i => (int)nodes[i].ParentIndex);
        for (int i = 0; i < nodes.Count; i++)
        {
            int first = nodes[i].FirstChildIndex;
            int previous = -1, count = 0;
            var expected = children[i];
            int next = first;
            while ((uint)next < (uint)nodes.Count && nodes[next].ParentIndex == i &&
                   nodes[next].PreviousSiblingIndex == previous && count < expected.Count())
            {
                previous = next;
                next = nodes[next].NextSiblingIndex;
                count++;
            }
            if (next == -1 && count == expected.Count())
                continue;

            var ordered = expected.ToArray();
            nodes[i].FirstChildIndex = (short)ordered.FirstOrDefault(-1);
            for (int k = 0; k < ordered.Length; k++)
            {
                var child = nodes[ordered[k]];
                child.PreviousSiblingIndex = (short)(k == 0 ? -1 : ordered[k - 1]);
                child.NextSiblingIndex = (short)(k == ordered.Length - 1 ? -1 : ordered[k + 1]);
            }
            notes.Add($"Rebuilt child links for node {i} from parent indices.");
        }
    }

    private static FLVER2.BufferLayout EditableLayout(FLVER2 flver, FLVER2.Mesh mesh, FLVER2.VertexBuffer vb)
    {
        var layout = flver.BufferLayouts[vb.LayoutIndex];
        if (!flver.Meshes.Any(other => other != mesh && other.VertexBuffers.Any(b => b.LayoutIndex == vb.LayoutIndex)))
            return layout;

        var copy = new FLVER2.BufferLayout();
        foreach (var m in layout)
            copy.Add(new FLVER.LayoutMember(m) { SpecialModifier = m.SpecialModifier });
        vb.LayoutIndex = flver.BufferLayouts.Count;
        flver.BufferLayouts.Add(copy);
        return copy;
    }

    private static void UpgradeBoneIndicesLayoutToUShort4(FLVER2 flver, FLVER2.Mesh mesh)
    {
        static bool NeedsUpgrade(FLVER.LayoutMember member) =>
            member.Semantic == FLVER.LayoutSemantic.BoneIndices &&
            member.Type is FLVER.LayoutType.UByte4 or FLVER.LayoutType.Byte4 or FLVER.LayoutType.Byte4E;

        foreach (var vb in mesh.VertexBuffers)
        {
            if (flver.BufferLayouts[vb.LayoutIndex].Any(NeedsUpgrade))
            {
                foreach (var member in EditableLayout(flver, mesh, vb).Where(NeedsUpgrade))
                    member.Type = FLVER.LayoutType.UShort4;
            }
        }
    }

    private static void PopulateErCharacterNodeFlags(FLVER2 flver, HashSet<int> weightedBoneIndices)
    {
        if (flver?.Nodes == null || flver.Nodes.Count == 0)
            return;

        var meshNodeIndices = new HashSet<int>();
        foreach (var mesh in flver.Meshes)
        {
            if (mesh.NodeIndex >= 0 && mesh.NodeIndex < flver.Nodes.Count)
                meshNodeIndices.Add(mesh.NodeIndex);
        }

        var dummyOwnerIndices = new HashSet<int>();
        if (flver.Dummies != null)
        {
            foreach (var d in flver.Dummies)
            {
                if (d.AttachBoneIndex >= 0 && d.AttachBoneIndex < flver.Nodes.Count)
                    dummyOwnerIndices.Add(d.AttachBoneIndex);
                if (d.ParentBoneIndex >= 0 && d.ParentBoneIndex < flver.Nodes.Count)
                    dummyOwnerIndices.Add(d.ParentBoneIndex);
            }
        }

        for (int i = 0; i < flver.Nodes.Count; i++)
        {
            var node = flver.Nodes[i];
            if ((node.Flags & FLVER.Node.NodeFlags.Disabled) != 0)
                continue;

            var flags = node.Flags;
            if (meshNodeIndices.Contains(i))
                flags |= FLVER.Node.NodeFlags.Mesh;
            if (dummyOwnerIndices.Contains(i))
                flags |= FLVER.Node.NodeFlags.DummyOwner;
            if ((weightedBoneIndices != null && weightedBoneIndices.Contains(i)) || !meshNodeIndices.Contains(i))
                flags |= FLVER.Node.NodeFlags.Bone;

            node.Flags = flags;
        }
    }

    private static void EnsureCharacterVertexColorLayouts(FLVER2 flver)
    {
        if (flver?.Meshes == null || flver.BufferLayouts == null)
            return;

        var white = new FLVER.VertexColor(255, 255, 255, 255);
        foreach (var mesh in flver.Meshes)
        {
            if (mesh?.VertexBuffers == null || mesh.VertexBuffers.Count == 0)
                continue;

            bool hasVertexColor1 = mesh.VertexBuffers.Any(vb =>
                vb.LayoutIndex >= 0 && vb.LayoutIndex < flver.BufferLayouts.Count
                && flver.BufferLayouts[vb.LayoutIndex].Any(m =>
                    m.Semantic == FLVER.LayoutSemantic.VertexColor && m.Index == 1));

            if (!hasVertexColor1)
            {
                var targetVb = mesh.VertexBuffers.FirstOrDefault(vb =>
                    vb.LayoutIndex >= 0 && vb.LayoutIndex < flver.BufferLayouts.Count
                    && flver.BufferLayouts[vb.LayoutIndex].Any(m => m.Semantic == FLVER.LayoutSemantic.UV))
                    ?? mesh.VertexBuffers.FirstOrDefault(vb =>
                        vb.LayoutIndex >= 0 && vb.LayoutIndex < flver.BufferLayouts.Count);

                if (targetVb != null)
                {
                    var layout = EditableLayout(flver, mesh, targetVb);
                    int uvIdx = layout.FindIndex(m => m.Semantic == FLVER.LayoutSemantic.UV);
                    var member = new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.VertexColor, 1);
                    if (uvIdx >= 0)
                        layout.Insert(uvIdx, member);
                    else
                        layout.Add(member);
                }
            }

            int neededColors = mesh.VertexBuffers
                .Where(vb => vb.LayoutIndex >= 0 && vb.LayoutIndex < flver.BufferLayouts.Count)
                .Sum(vb => flver.BufferLayouts[vb.LayoutIndex].Count(m => m.Semantic == FLVER.LayoutSemantic.VertexColor));

            if (neededColors > 0 && mesh.Vertices != null)
            {
                foreach (var v in mesh.Vertices)
                {
                    while (v.Colors.Count < neededColors)
                        v.Colors.Add(white);
                }
            }
        }
    }

    private static string ResolveValidatedErChrMatbin(string preferredPath, MaterialBank erMaterialBank, string fallbackPath)
    {
        if (erMaterialBank == null || erMaterialBank.MATBINs.IsEmpty)
            return preferredPath;

        return FindErMatbin(erMaterialBank, preferredPath) != null ? preferredPath : fallbackPath;
    }

    internal static Func<string, MATBIN> CreateSourceMaterialLookup(
        ERCrossGameSourceMount mount, ERPortSourceGame game, List<string> warnings)
    {
        if (mount == null)
            return null;

        bool legacy = game is ERPortSourceGame.DS3 or ERPortSourceGame.Sekiro;
        string[] paths = legacy ? ["/mtd/allmaterialbnd.mtdbnd.dcx"]
            : ["/material/allmaterial.matbinbnd.dcx", "/material/allmaterial_dlc02.matbinbnd.dcx", "/material/allmaterial.matbinbnd.devpatch.dcx"];
        var entries = new Dictionary<string, Memory<byte>>(StringComparer.OrdinalIgnoreCase);
        var cache = new Dictionary<string, MATBIN>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            try
            {
                var bytes = mount.ReadFileBytes(path);
                if (bytes == null)
                    continue;
                using var binder = BND4.Read(bytes);
                foreach (var file in binder.Files)
                {
                    if (file.Name?.EndsWith(legacy ? ".mtd" : ".matbin", StringComparison.OrdinalIgnoreCase) == true)
                        entries[Path.GetFileNameWithoutExtension(file.Name.Replace('\\', '/'))] = file.Bytes;
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Source material binder '{path}' unreadable: {ex.Message}. Using inline paths.");
            }
        }

        return stem =>
        {
            if (!entries.TryGetValue(stem, out var bytes))
                return null;
            if (cache.TryGetValue(stem, out var cached))
                return cached;
            try
            {
                if (!legacy)
                    return cache[stem] = MATBIN.Read(bytes);
                var mtd = MTD.Read(bytes);
                // Only fixed paths in extended MTD textures can supply missing FLVER references.
                return cache[stem] = new MATBIN
                {
                    Samplers = mtd.Textures.Where(t => t.Extended && !string.IsNullOrWhiteSpace(t.Path))
                        .Select(t => new MATBIN.Sampler { Type = t.Type, Path = t.Path, Unk14 = Vector2.One }).ToList()
                };
            }
            catch (Exception ex)
            {
                warnings.Add($"Source material '{stem}' unreadable: {ex.Message}. Using inline paths.");
                return cache[stem] = null;
            }
        };
    }

    private static void InlineMissingTexturePathsFromMatbin(FLVER2.Material mat, string origMtd, Func<string, MATBIN> lookup)
    {
        var stem = Path.GetFileNameWithoutExtension((origMtd ?? "").Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(stem))
            return;

        var mb = lookup(stem);
        if (mb?.Samplers == null || mb.Samplers.Count == 0)
            return;

        foreach (var s in mb.Samplers)
        {
            if (string.IsNullOrWhiteSpace(s.Path) || string.IsNullOrWhiteSpace(s.Type))
                continue;
            var role = GetTextureRoleKey(s.Type, s.Path);
            if (mat.Textures.Any(t => string.Equals(t.ParamName, s.Type, StringComparison.OrdinalIgnoreCase) ||
                (role != "" && role == GetTextureRoleKey(t.ParamName, t.Path))))
                continue;
            var scale = s.Unk14 == Vector2.Zero ? Vector2.One : s.Unk14;
            mat.Textures.Add(new FLVER2.Texture(s.Type, s.Path, scale, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0f, 0f, 0f));
        }

        foreach (var tex in mat.Textures)
        {
            if (!string.IsNullOrWhiteSpace(tex.Path))
                continue;

            var exact = mb.Samplers.FirstOrDefault(s =>
                !string.IsNullOrWhiteSpace(s.Path)
                && string.Equals(s.Type, tex.ParamName, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                tex.Path = exact.Path;
                continue;
            }

            var role = GetTextureRoleKey(tex.ParamName, "");
            if (!string.IsNullOrEmpty(role))
            {
                var byRole = mb.Samplers.FirstOrDefault(s =>
                    !string.IsNullOrWhiteSpace(s.Path)
                    && GetTextureRoleKey(s.Type, s.Path) == role
                    && !IsDummyOrEmptyTexturePath(s.Path));
                if (byRole != null)
                    tex.Path = byRole.Path;
            }
        }
    }

    private static string GetTextureRoleKey(string paramName, string path)
    {
        var pl = (paramName ?? "").ToLowerInvariant();
        var tl = (path ?? "").ToLowerInvariant();
        if (pl.Contains("albedo") || pl.Contains("diffuse") || tl.EndsWith("_a.tif") || tl.EndsWith("_a.tga")) return "albedo";
        if (pl.Contains("normal") || pl.Contains("bump") || tl.EndsWith("_n.tif") || tl.EndsWith("_n.tga")) return "normal";
        if (pl.Contains("metallic") || pl.Contains("specular") || pl.Contains("reflect") || tl.EndsWith("_r.tif") || tl.EndsWith("_m.tif") || tl.EndsWith("_s.tif")) return "spec";
        if (pl.Contains("emissive") || tl.EndsWith("_e.tif")) return "emissive";
        return "";
    }

    private static bool HasRealEmissiveTexture(FLVER2.Material mat)
    {
        return mat.Textures.Any(t =>
            !IsDummyOrEmptyTexturePath(t.Path)
            && ((t.ParamName ?? "").Contains("Emissive", StringComparison.OrdinalIgnoreCase)
                || (t.Path ?? "").Contains("_e.", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsDummyOrEmptyTexturePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        var file = Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).ToLowerInvariant();
        return file.Contains("systex_") || file.Contains("dummy");
    }

    private static int ScoreTextureCandidate(string path, string paramName)
    {
        if (string.IsNullOrWhiteSpace(path))
            return 0;
        if (IsDummyOrEmptyTexturePath(path))
            return 1;

        var file = Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).ToLowerInvariant();
        if (file.EndsWith("_r") || file.EndsWith("_m"))
            return 20;
        if (file.EndsWith("_s"))
            return 15;
        return 10;
    }

    public static string NormalizeTexturePathForEr(string sourcePath, bool isCharacter = true)
    {
        var trimmed = (sourcePath ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed))
            return "";

        var file = Path.GetFileName(trimmed.Replace('\\', '/'));
        if (file.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
        {
            file = Path.ChangeExtension(file, ".tif");
        }

        if (file.StartsWith("SYSTEX_", StringComparison.OrdinalIgnoreCase))
            return $@"N:\GR\data\other\SysTex\{file}";
        return isCharacter ? $@"N:\GR\data\INTERROOT_win64\chr\tex\{file}" : file;
    }

    public static List<(string Name, TPF Tpf)> ExtractAndNormalizeTpfsFromBinder(
        byte[] binderBytes,
        out int textureCount)
    {
        var list = new List<(string Name, TPF Tpf)>();
        textureCount = 0;
        if (binderBytes == null || binderBytes.Length == 0)
            return list;

        using var bnd = BND4.Read(binderBytes);
        foreach (var f in bnd.Files)
        {
            if (!f.Name.EndsWith(".tpf", StringComparison.OrdinalIgnoreCase)
                && !f.Name.EndsWith(".tpf.dcx", StringComparison.OrdinalIgnoreCase))
                continue;

            var tpf = ReadPcTpf(f.Bytes, f.Name);
            textureCount += tpf.Textures.Count;
            list.Add((Path.GetFileName(f.Name.Replace(".tpf.dcx", ".tpf", StringComparison.OrdinalIgnoreCase)), tpf));
        }
        return list;
    }

    private static TPF ReadPcTpf(Memory<byte> payload, string name)
    {
        try
        {
            var tpf = TPF.Read(payload);
            if (tpf.Platform != TPF.TPFPlatform.PC)
                throw new InvalidDataException($"Unsupported {tpf.Platform} texture format. Supply PC DDS textures.");
            foreach (var texture in tpf.Textures)
            {
                if (string.IsNullOrWhiteSpace(texture.Name) || texture.Bytes.Length < 128 || !texture.Bytes.AsSpan().StartsWith("DDS "u8))
                    throw new InvalidDataException($"Missing name or invalid DDS payload for '{texture.Name}'.");
                var dds = new DDS(texture.Bytes);
                if (dds.dwWidth <= 0 || dds.dwHeight <= 0 || texture.Bytes.Length <= dds.DataOffset)
                    throw new InvalidDataException($"Invalid DDS dimensions or missing pixels for '{texture.Name}'.");
            }
            tpf.Compression = DCX.Type.None;
            return tpf;
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Cannot import '{name}': {ex.Message}", ex);
        }
    }

    private static TPF.Texture CopyTexture(TPF.Texture source, string name) =>
        new(TPF.TPFPlatform.PC)
        {
            Name = name,
            Format = source.Format,
            Type = source.Type,
            Mipmaps = source.Mipmaps,
            Flags1 = source.Flags1,
            Bytes = source.Bytes,
            Header = source.Header,
            FloatStruct = source.FloatStruct
        };

    public static byte[] PackErTexBnd(string assetId, IReadOnlyList<(string Name, TPF Tpf)> tpfs)
        => PackErChrTexBnd(assetId, tpfs, "h");

    public static byte[] PackErChrTexBnd(string dstChr, IReadOnlyList<(string Name, TPF Tpf)> tpfs, string lodSuffix, List<string> warnings = null)
    {
        using var bnd = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        var merged = new TPF();
        var seenTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool isLowLod = string.Equals(lodSuffix, "l", StringComparison.OrdinalIgnoreCase);
        var fallbackCount = 0;
        var textures = tpfs.SelectMany(t => t.Tpf.Textures)
            .OrderByDescending(t => t.Name.EndsWith("_l", StringComparison.OrdinalIgnoreCase) == isLowLod);
        foreach (var texture in textures)
        {
            bool low = texture.Name.EndsWith("_l", StringComparison.OrdinalIgnoreCase);
            var stem = low ? texture.Name[..^2] : texture.Name;
            var name = isLowLod ? stem + "_l" : stem;
            if (!seenTex.Add(name))
                continue;
            merged.Textures.Add(CopyTexture(texture, name));
            if (low != isLowLod)
                fallbackCount++;
        }
        if (merged.Textures.Count == 0)
            throw new InvalidDataException($"No PC textures for {dstChr}_{lodSuffix}.");
        if (fallbackCount > 0)
            warnings?.Add($"{dstChr}_{lodSuffix}: reused {fallbackCount} texture(s) from the other LOD without resampling.");

        var suffix = string.IsNullOrWhiteSpace(lodSuffix) ? "" : $"_{lodSuffix}";
        bnd.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            100,
            $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\{dstChr}{suffix}.tpf",
            merged.Write())
        {
            CompressionType = DCX.Type.None
        });

        var bytes = bnd.Write();
        using var check = BND4.Read(bytes);
        var entry = check.Files.Single();
        var reloaded = ReadPcTpf(entry.Bytes, entry.Name);
        if (entry.ID != 100 || !seenTex.SetEquals(reloaded.Textures.Select(t => t.Name)))
            throw new InvalidDataException($"Texture binder validation failed for {dstChr}_{lodSuffix}.");
        return bytes;
    }

    public static ERAssetPortResult PortStaticAssetAsErAeg(
        ProjectEntry erProject,
        ERPortSourceGame sourceGame,
        byte[] sourceBinderBytes,
        string targetAegId,
        bool bakeCollision = true,
        ERWorldCreatorConstants.ERCollisionSurfacePreset surfacePreset = null,
        ERCrossGameSourceMount mount = null,
        Action<Action> publish = null,
        CancellationToken token = default)
    {
        var result = new ERAssetPortResult();
        if (erProject?.VFS?.ProjectFS == null || erProject.Locator == null)
        {
            result.Error = "No active writable Elden Ring project loaded.";
            return result;
        }

        if (sourceBinderBytes == null || sourceBinderBytes.Length == 0)
        {
            result.Error = "Source asset binder is empty or missing.";
            return result;
        }

        var normAeg = (targetAegId ?? "").Trim().ToLowerInvariant();
        if (!Regex.IsMatch(normAeg, @"^aeg[0-9]{3}_[0-9]{3}$"))
        {
            result.Error = "Target AEG ID must match 'aegXXX_XXX' (e.g., aeg950_001).";
            return result;
        }

        surfacePreset ??= ERWorldCreatorConstants.CollisionSurfacePresets[0];

        try
        {
            token.ThrowIfCancellationRequested();
            var batch = new ERPortFileBatch(erProject, allowOverwrite: false);
            if (mount != null)
            {
                batch.RejectSource(mount.RootDirectory);
                result.Warnings.AddRange(mount.MountWarnings);
            }

            using var srcBnd = BND4.Read(sourceBinderBytes);
            var models = srcBnd.Files.Where(f => f.Name?.EndsWith(".flver", StringComparison.OrdinalIgnoreCase) == true ||
                f.Name?.EndsWith(".flver.dcx", StringComparison.OrdinalIgnoreCase) == true).OrderBy(f => f.ID).ToList();
            if (models.Count == 0)
                throw new InvalidDataException("No .flver mesh found inside the source binder.");
            if (models.Count > 1)
                result.Warnings.Add($"Multiple models found. Ported '{models[0].Name}' only; skipped {models.Count - 1} additional FLVER(s).");
            var sourceFlver = FLVER2.Read(models[0].Bytes);
            if (!sourceFlver.Meshes.Any(m => m.Vertices.Count > 0 && m.FaceSets.Any(f => f.Indices.Count >= 3)))
                throw new InvalidDataException("The selected FLVER has no triangles.");
            var erFlver = ConvertFlverToEldenRing(sourceFlver, sourceGame, isSkinnedCharacter: false, out var notes);
            result.Notes.AddRange(notes);

            var materialBank = erProject.Handler?.MaterialData?.PrimaryBank;
            token.ThrowIfCancellationRequested();
            var lookup = CreateSourceMaterialLookup(mount, sourceGame, result.Warnings);
            result.RemappedMaterialCount = RemapMaterialsToEldenRing(erFlver, sourceGame, false, materialBank, result.Notes, lookup);
            result.ConvertedMeshCount = erFlver.Meshes.Count;
            var upper = normAeg.ToUpperInvariant();
            var group = upper[..6];
            var tpfs = ExtractAndNormalizeTpfsFromBinder(sourceBinderBytes, out _);
            token.ThrowIfCancellationRequested();
            StageAssetTextures(batch, erFlver, upper, tpfs, mount, models[0].Name, result, token);

            using var geomBnd = new BND4
            {
                Version = ERWorldCreatorConstants.ErBinderVersion,
                Compression = ERWorldCreatorConstants.ErDcxType
            };

            geomBnd.Files.Add(new BinderFile(
                Binder.FileFlags.Flag1,
                200,
                $@"N:\GR\data\INTERROOT_win64\asset\aeg\{group}\{upper}\sib\{upper}.flver",
                erFlver.Write(DCX.Type.None))
            {
                CompressionType = DCX.Type.None
            });

            var geomVfs = ERWorldCreatorConstants.GetAssetGeomBndVfsPath(normAeg);
            var geometryBytes = geomBnd.Write();
            using var reopened = BND4.Read(geometryBytes);
            var model = FLVER2.Read(reopened.Files.Single(f => f.ID == 200).Bytes);
            if (model.Header.Version != ERWorldCreatorConstants.ErFlverVersion ||
                model.Meshes.Count != erFlver.Meshes.Count || model.Meshes.Any(m => (uint)m.MaterialIndex >= (uint)model.Materials.Count))
                throw new InvalidDataException("Exported AEG has an incompatible mesh or material reference.");
            batch.Add(geomVfs, geometryBytes);
            result.TargetAegId = upper;
            result.GeomBndVfsPath = geomVfs;

            var hiVfs = ERWorldCreatorConstants.GetAssetGeomHkxBndVfsPath(normAeg, "h");
            var loVfs = ERWorldCreatorConstants.GetAssetGeomHkxBndVfsPath(normAeg, "l");
            if (bakeCollision)
            {
                var extracted = ERHavokCollisionBuilder.ExtractFromFlver2(model, Matrix4x4.Identity, surfacePreset.HitMaterialId);
                if (extracted.TriangleCount == 0)
                    throw new InvalidDataException("No usable triangles for AEG collision. Check source geometry or disable collision baking.");
                foreach (var (suffix, path) in new[] { ("h", hiVfs), ("l", loVfs) })
                {
                    token.ThrowIfCancellationRequested();
                    var doc = ERHavokCollisionBuilder.BuildStandaloneErDocument(
                        extracted.Vertices, extracted.Indices, extracted.TriangleMaterials,
                        $"{upper}_{suffix}", surfacePreset.HitMaterialId);
                    var bytes = ERHavokCollisionBuilder.PackAssetGeomHkxBnd(normAeg, doc, suffix);
                    using var binder = BND4.Read(bytes);
                    var hkx = binder.Files.Single(f => f.ID == 300);
                    var check = ERHavokCollisionValidator.ValidateDocument(
                        HavokFile.Read(hkx.Bytes.ToArray(), HavokProfile.ER), path, extracted.TriangleCount);
                    if (!check.IsValid)
                        throw new InvalidDataException($"Invalid {suffix} collision: {string.Join(", ", check.Errors)}");
                    result.Warnings.AddRange(check.Warnings);
                    batch.Add(path, bytes);
                }
                result.GeomHkxHiVfsPath = hiVfs;
                result.GeomHkxLoVfsPath = loVfs;
                result.CollisionTriangleCount = extracted.TriangleCount;
            }

            void Finish()
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    var locator = erProject.Locator;
                    if (locator.AssetFiles.Entries.Any(f => string.Equals(f.Filename, normAeg, StringComparison.OrdinalIgnoreCase)) ||
                        locator.HavokAssetFiles.Entries.Any(f => string.Equals(f.Filename, normAeg + "_h", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(f.Filename, normAeg + "_l", StringComparison.OrdinalIgnoreCase)) ||
                        (!bakeCollision && (erProject.VFS.ProjectFS.FileExists(hiVfs) || erProject.VFS.ProjectFS.FileExists(loVfs))))
                        throw new IOException($"'{upper}' already has geometry or collision. Choose a free AEG ID.");
                    batch.Commit();
                    ERCustomShapeBuilder.RegisterAssetLocatorEntry(locator.AssetFiles, geomVfs, normAeg, "geombnd");
                    if (result.TextureVfsPath != "")
                        ERCustomShapeBuilder.RegisterAssetLocatorEntry(locator.TextureFiles, result.TextureVfsPath, "aet" + normAeg[3..], "tpf");
                    if (bakeCollision)
                    {
                        ERCustomShapeBuilder.RegisterAssetLocatorEntry(locator.HavokAssetFiles, hiVfs, $"{normAeg}_h", "geomhkxbnd");
                        ERCustomShapeBuilder.RegisterAssetLocatorEntry(locator.HavokAssetFiles, loVfs, $"{normAeg}_l", "geomhkxbnd");
                    }
                    InvalidateAndRefreshAssetVisuals(erProject, normAeg, upper, result.GeomHkxHiVfsPath, result.GeomHkxLoVfsPath);
                    result.Success = true;
                    result.Summary = $"Ported {sourceGame} asset -> {upper} | Meshes={result.ConvertedMeshCount} | Mats={result.RemappedMaterialCount} | Textures={result.RepackedTextureCount} | ColTris={result.CollisionTriangleCount}";
                }
                catch (Exception ex)
                {
                    result.Error = $"Static asset port failed: {ex.Message}";
                }
            }
            if (publish == null) Finish();
            else publish(Finish);
        }
        catch (Exception ex)
        {
            result.Error = $"Static asset port failed: {ex.Message}";
        }
        return result;
    }

    // Smithbox resolves AET textures by the first ten characters of the name (ResourceFallbacks / PathBuilder).
    private static void StageAssetTextures(ERPortFileBatch batch, FLVER2 model, string upper,
        List<(string Name, TPF Tpf)> tpfs, ERCrossGameSourceMount mount, string modelPath, ERAssetPortResult result, CancellationToken token)
    {
        var slots = model.Materials.SelectMany(m => m.Textures).Where(t => !IsDummyOrEmptyTexturePath(t.Path))
            .GroupBy(t => Path.GetFileNameWithoutExtension(t.Path), StringComparer.OrdinalIgnoreCase).ToList();
        if (slots.Count == 0)
        {
            result.Warnings.Add("No non-dummy texture paths were resolved. Check source material binders and ER preset defaults.");
            return;
        }

        var needed = slots.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, TPF.Texture>(StringComparer.OrdinalIgnoreCase);
        void Collect(TPF tpf)
        {
            foreach (var tex in tpf.Textures)
            {
                if (needed.Remove(tex.Name))
                    found.Add(tex.Name, tex);
            }
        }
        foreach (var (_, tpf) in tpfs)
            Collect(tpf);
        if (mount != null && needed.Count > 0)
            CollectExternalTextures(mount, modelPath, needed, Collect, token);
        if (needed.Count > 0)
            throw new InvalidDataException($"Missing PC textures: {string.Join(", ", needed.Take(8))}. Include the source map TPF archives or AET files.");

        var aet = "AET" + upper[3..];
        var packed = new TPF();
        foreach (var group in slots)
        {
            var name = $"{aet}_{group.Key}";
            packed.Textures.Add(CopyTexture(found[group.Key], name));
            foreach (var slot in group)
                slot.Path = $@"N:\GR\data\Asset\Environment\texture\{aet[..6]}\{name}.tif";
        }

        var vfs = $"/asset/aet/{aet[..6]}/{aet}.tpf.dcx".ToLowerInvariant();
        var bytes = packed.Write(ERWorldCreatorConstants.ErDcxType);
        var check = ReadPcTpf(bytes, vfs);
        if (!packed.Textures.Select(t => t.Name).SequenceEqual(check.Textures.Select(t => t.Name)))
            throw new InvalidDataException($"Texture references changed during export: {vfs}.");
        batch.Add(vfs, bytes);
        result.TextureVfsPath = vfs;
        result.RepackedTextureCount = check.Textures.Count;
    }

    private static void CollectExternalTextures(ERCrossGameSourceMount mount, string modelPath, HashSet<string> needed, Action<TPF> collect, CancellationToken token)
    {
        foreach (var id in needed.Where(n => Regex.IsMatch(n, @"^aet[0-9]{3}_[0-9]{3}", RegexOptions.IgnoreCase))
                     .Select(n => n[..10].ToLowerInvariant()).Distinct().ToList())
        {
            token.ThrowIfCancellationRequested();
            var path = $"/asset/aet/{id[..6]}/{id}.tpf.dcx";
            var data = mount.ReadFileBytes(path);
            if (data != null)
                collect(ReadPcTpf(data, path));
        }

        var areas = needed.Append(modelPath).Select(p => Regex.Match(p, @"(?:^|[\\/])(m[0-9]{2})[_\\/]", RegexOptions.IgnoreCase))
            .Where(m => m.Success).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().ToList();
        foreach (var area in areas)
        {
            var folder = $"/map/{area}";
            if (needed.Count == 0 || !mount.VFS.TryGetDirectory(folder, out var directory))
                continue;

            foreach (var file in directory.EnumerateFileNames().Where(f => f.EndsWith(".tpfbhd", StringComparison.OrdinalIgnoreCase)))
            {
                if (needed.Count == 0)
                    break;
                token.ThrowIfCancellationRequested();
                var header = $"{folder}/{file}";
                var data = Path.ChangeExtension(header, ".tpfbdt");
                if (!mount.FileExists(data))
                    throw new InvalidDataException($"Missing texture archive '{data}' for '{header}'.");
                var loose = mount.VFS.GetFile(data) as RealVirtualFileSystem.RealVirtualFile;
                using var payload = loose == null ? mount.VFS.MemoryMapFileOrThrow(data) : null;
                var metadata = mount.ReadFileBytes(header);
                using var reader = loose == null ? new BXF4Reader(metadata, payload.Memory) : new BXF4Reader(metadata, loose.path);
                foreach (var entry in reader.Files)
                {
                    var stem = Path.GetFileNameWithoutExtension(entry.Name.Replace(".tpf.dcx", ".tpf", StringComparison.OrdinalIgnoreCase));
                    if (needed.Any(n => n.Equals(stem, StringComparison.OrdinalIgnoreCase) || n.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase)))
                        collect(ReadPcTpf(reader.ReadFile(entry), entry.Name));
                }
            }
        }
    }

    private static void InvalidateAndRefreshAssetVisuals(
        ProjectEntry erProject,
        string normAeg,
        string upperAeg,
        string hiVfs,
        string loVfs)
    {
        if (Smithbox.Instance?.HasRenderer != true || erProject == null)
            return;

        try
        {
            var geomRel = ERWorldCreatorConstants.ToProjectRelativePath(ERWorldCreatorConstants.GetAssetGeomBndVfsPath(normAeg));
            ResourceManager.DefaultPool.UnloadContainer(geomRel);
            if (!string.IsNullOrEmpty(hiVfs))
                ResourceManager.DefaultPool.UnloadContainer(ERWorldCreatorConstants.ToProjectRelativePath(hiVfs));
            if (!string.IsNullOrEmpty(loVfs))
                ResourceManager.DefaultPool.UnloadContainer(ERWorldCreatorConstants.ToProjectRelativePath(loVfs));

            if (ResourceManager.DefaultPool.TryFind<FlverResource>(normAeg, out var flverHandle) && flverHandle != null)
            {
                MeshProviderCache.InvalidateMeshProvider(flverHandle);
            }

            var maps = erProject.Handler?.MapData?.PrimaryBank?.Maps;
            if (maps != null)
            {
                foreach (var wrapper in maps.Values)
                {
                    var map = wrapper?.MapContainer;
                    if (map == null)
                        continue;

                    foreach (var ent in map.Objects.OfType<MsbEntity>())
                    {
                        var model = ent.GetPartModelName() ?? ent.ModelName;
                        if (string.Equals(model, upperAeg, StringComparison.OrdinalIgnoreCase))
                        {
                            ent.RefreshModel();
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Smithbox.LogError(typeof(ERCrossGameFlverMaterialConverter), $"Viewport refresh warning for '{upperAeg}': {ex.Message}", ex);
        }
    }

    public static FLVER2.SkeletonSet BuildSkeletonSetFromNodes(IReadOnlyList<FLVER.Node> nodes)
    {
        var set = new FLVER2.SkeletonSet();
        if (nodes == null || nodes.Count == 0)
            return set;

        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            set.BaseSkeleton.Add(new FLVER2.SkeletonSet.Bone(i)
            {
                ParentIndex = n.ParentIndex,
                FirstChildIndex = n.FirstChildIndex,
                NextSiblingIndex = n.NextSiblingIndex,
                PreviousSiblingIndex = n.PreviousSiblingIndex
            });
            set.AllSkeletons.Add(new FLVER2.SkeletonSet.Bone(i)
            {
                ParentIndex = n.ParentIndex,
                FirstChildIndex = n.FirstChildIndex,
                NextSiblingIndex = n.NextSiblingIndex,
                PreviousSiblingIndex = n.PreviousSiblingIndex
            });
        }

        return set;
    }
}
