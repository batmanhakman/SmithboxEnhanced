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

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed class ERAssetPortResult
{
    public bool Success { get; set; }
    public string TargetAegId { get; set; } = "";
    public string GeomBndVfsPath { get; set; } = "";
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
/// Milestone 5 (M5.2 / M5.3 / M5.4): Converts Dark Souls 3 & Nightreign FLVER2 models to Elden Ring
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
        if (isSkinnedCharacter)
            source.Header.Unk5D = 2;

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
        if (sourceGame == ERPortSourceGame.DS3)
        {
            source.GXLists.Clear();
            if (isSkinnedCharacter)
            {
                source.GXLists.Add(CreateStandardErChrGxList());
                foreach (var mat in source.Materials)
                    mat.GXIndex = 0;
                notes.Add("Replaced DS3 GXLists with ER GX00 (unk04=102) and assigned Material.GXIndex = 0.");
            }
            else
            {
                foreach (var mat in source.Materials)
                    mat.GXIndex = -1;
                notes.Add("Cleared DS3 GXLists and reset Material.GXIndex = -1 for ER MATBIN compatibility.");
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
            bool meshIsSkinned = isSkinnedCharacter && (mesh.UseBoneWeights || MeshHasSkinningBuffer(source, mesh));
            mesh.UseBoneWeights = meshIsSkinned;

            if (mesh.NodeIndex >= source.Nodes.Count)
                mesh.NodeIndex = -1;

            int maxBoneIndex = Math.Max(0, source.Nodes.Count - 1);
            bool hasLocalBoneIndices = meshIsSkinned && source.Nodes.Count > 0 && mesh.BoneIndices.Count > 0;
            int maxResolvedBoneIndex = 0;

            Vector3 meshMin = new(float.MaxValue);
            Vector3 meshMax = new(float.MinValue);

            foreach (var v in mesh.Vertices)
            {
                hasAnyVert = true;
                meshMin = Vector3.Min(meshMin, v.Position);
                meshMax = Vector3.Max(meshMax, v.Position);
                globalMin = Vector3.Min(globalMin, v.Position);
                globalMax = Vector3.Max(globalMax, v.Position);

                if (meshIsSkinned && source.Nodes.Count > 0)
                {
                    var bi = v.BoneIndices;
                    var bw = v.BoneWeights;
                    float sum = 0f;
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
                        if (bw[k] < 0f || float.IsNaN(bw[k]))
                        {
                            bw[k] = 0f;
                            modified = true;
                        }
                        sum += bw[k];
                    }

                    if (sum <= 1e-5f)
                    {
                        bi[0] = 0;
                        bw[0] = 1.0f;
                        bw[1] = bw[2] = bw[3] = 0f;
                        modified = true;
                    }
                    else if (MathF.Abs(sum - 1.0f) > 0.01f)
                    {
                        float inv = 1.0f / sum;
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
                UpgradeBoneIndicesLayoutToShort4(source, mesh);
                notes.Add($"Mesh[{mIdx}]: upgraded BoneIndices layout UByte4 -> Short4 (max bone {maxResolvedBoneIndex}).");
            }

            if (mesh.Vertices.Count == 0)
            {
                meshMin = Vector3.Zero;
                meshMax = Vector3.Zero;
            }

            mesh.BoundingBox ??= new FLVER2.Mesh.BoundingBoxes();
            if (isSkinnedCharacter)
            {
                // ER 0x2001A character Mesh.BoundingBox uses OBB layout:
                // Min = positive half-extents, Max = Euler rotation (radians), Unk = center.
                if (mesh.Vertices.Count == 0)
                {
                    mesh.BoundingBox.Min = Vector3.Zero;
                    mesh.BoundingBox.Max = Vector3.Zero;
                    mesh.BoundingBox.Unk = Vector3.Zero;
                }
                else
                {
                    var center = (meshMin + meshMax) * 0.5f;
                    var halfExtents = Vector3.Max((meshMax - meshMin) * 0.5f, new Vector3(0.05f));
                    mesh.BoundingBox.Min = halfExtents;
                    mesh.BoundingBox.Max = Vector3.Zero;
                    mesh.BoundingBox.Unk = center;
                }
            }
            else
            {
                mesh.BoundingBox.Min = meshMin;
                mesh.BoundingBox.Max = meshMax;
                mesh.BoundingBox.Unk = Vector3.Zero;
            }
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

            if (sourceMatbinLookup != null && (mat.Textures.Count == 0 || mat.Textures.Any(t => string.IsNullOrWhiteSpace(t.Path))))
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
            if (sourceGame != ERPortSourceGame.Nightreign || matChanged)
            {
                var bestBySlot = new Dictionary<string, (FLVER2.Texture Tex, int Score)>(StringComparer.OrdinalIgnoreCase);
                var slotOrder = new List<string>();

                foreach (var tex in mat.Textures)
                {
                    if (!string.IsNullOrEmpty(tex.Path))
                        tex.Path = NormalizeTexturePathForEr(tex.Path);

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
                    if (!string.IsNullOrEmpty(tex.Path)
                        && (tex.Path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)
                            || tex.Path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)))
                    {
                        tex.Path = NormalizeTexturePathForEr(tex.Path);
                    }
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

            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (erMaterialBank.GetMatbin(stem) != null)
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

            var prefStem = Path.GetFileNameWithoutExtension(preferred);
            if (erMaterialBank.GetMatbin(prefStem) != null)
                return preferred;

            foreach (var fallback in new[] { ErChrMatbinAmsnStandard, ErChrMatbinAmsnEdgeAlpha, ErChrMatbinAmsnGlow })
            {
                if (erMaterialBank.GetMatbin(Path.GetFileNameWithoutExtension(fallback)) != null)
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

        if (lower.Contains("grass") || lower.Contains("foliage") || lower.Contains("leaf") || lower.Contains("tree"))
            return ErMapMatbinGrass;
        if (lower.Contains("dark") || lower.Contains("iron") || lower.Contains("metal") || lower.Contains("steel"))
            return ErMapMatbinDarkStone;

        return ErMapMatbinStone;
    }

    public static string RemapTextureSlotName(string sourceParamName, string texturePath, bool isCharacter)
        => RemapTextureSlotName(sourceParamName, texturePath, isCharacter, targetMatbinPath: null);

    public static string RemapTextureSlotName(string sourceParamName, string texturePath, bool isCharacter, string targetMatbinPath)
    {
        var p = (sourceParamName ?? "").Trim();
        var pl = p.ToLowerInvariant();
        var tl = (texturePath ?? "").ToLowerInvariant();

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

    private static bool MeshHasSkinningBuffer(FLVER2 flver, FLVER2.Mesh mesh)
    {
        if (flver?.BufferLayouts == null || mesh?.VertexBuffers == null)
            return false;

        foreach (var vb in mesh.VertexBuffers)
        {
            if (vb.LayoutIndex < 0 || vb.LayoutIndex >= flver.BufferLayouts.Count)
                continue;
            foreach (var member in flver.BufferLayouts[vb.LayoutIndex])
            {
                if (member.Semantic == FLVER.LayoutSemantic.BoneIndices || member.Semantic == FLVER.LayoutSemantic.BoneWeights)
                    return true;
            }
        }
        return false;
    }

    private static void UpgradeBoneIndicesLayoutToShort4(FLVER2 flver, FLVER2.Mesh mesh)
    {
        if (flver?.BufferLayouts == null || mesh?.VertexBuffers == null)
            return;

        foreach (var vb in mesh.VertexBuffers)
        {
            if (vb.LayoutIndex < 0 || vb.LayoutIndex >= flver.BufferLayouts.Count)
                continue;

            var layout = flver.BufferLayouts[vb.LayoutIndex];
            if (!layout.Any(m => m.Semantic == FLVER.LayoutSemantic.BoneIndices && m.Type == FLVER.LayoutType.UByte4))
                continue;

            bool shared = flver.Meshes.Any(other => !ReferenceEquals(other, mesh)
                && other.VertexBuffers.Any(ovb => ovb.LayoutIndex == vb.LayoutIndex));

            FLVER2.BufferLayout targetLayout = layout;
            if (shared)
            {
                targetLayout = new FLVER2.BufferLayout();
                foreach (var m in layout)
                {
                    targetLayout.Add(new FLVER.LayoutMember(m));
                }
                vb.LayoutIndex = flver.BufferLayouts.Count;
                flver.BufferLayouts.Add(targetLayout);
            }

            foreach (var m in targetLayout)
            {
                if (m.Semantic == FLVER.LayoutSemantic.BoneIndices && m.Type == FLVER.LayoutType.UByte4)
                    m.Type = FLVER.LayoutType.Short4;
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
                    var layout = flver.BufferLayouts[targetVb.LayoutIndex];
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

        var stem = Path.GetFileNameWithoutExtension(preferredPath);
        return erMaterialBank.GetMatbin(stem) != null ? preferredPath : fallbackPath;
    }

    private static void InlineMissingTexturePathsFromMatbin(FLVER2.Material mat, string origMtd, Func<string, MATBIN> lookup)
    {
        var stem = Path.GetFileNameWithoutExtension((origMtd ?? "").Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(stem))
            return;

        var mb = lookup(stem);
        if (mb?.Samplers == null || mb.Samplers.Count == 0)
            return;

        if (mat.Textures.Count == 0)
        {
            foreach (var s in mb.Samplers)
            {
                if (!string.IsNullOrWhiteSpace(s.Path))
                {
                    var scale = s.Unk14 == Vector2.Zero ? Vector2.One : s.Unk14;
                    mat.Textures.Add(new FLVER2.Texture(s.Type, s.Path, scale, FLVER2.Texture.TilingType.Repeat, FLVER2.Texture.TilingType.Repeat, 0f, 0f, 0f));
                }
            }
            return;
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

    public static string NormalizeTexturePathForEr(string sourcePath)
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

        return $@"N:\GR\data\INTERROOT_win64\chr\tex\{file}";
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

            try
            {
                var tpf = TPF.Read(f.Bytes.ToArray());
                tpf.Platform = TPF.TPFPlatform.PC;
                tpf.Compression = DCX.Type.None;
                foreach (var tex in tpf.Textures)
                    tex.Platform = TPF.TPFPlatform.PC;

                textureCount += tpf.Textures.Count;
                list.Add((Path.GetFileNameWithoutExtension(f.Name.Replace(".tpf.dcx", ".tpf", StringComparison.OrdinalIgnoreCase)) + ".tpf", tpf));
            }
            catch
            {
                // Skip non-PC or malformed sub-TPF gracefully
            }
        }

        return list;
    }

    public static byte[] PackErTexBnd(string assetId, IReadOnlyList<(string Name, TPF Tpf)> tpfs)
        => PackErChrTexBnd(assetId, tpfs, "h");

    public static byte[] PackErChrTexBnd(string dstChr, IReadOnlyList<(string Name, TPF Tpf)> tpfs, string lodSuffix)
    {
        var bnd = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        var merged = new TPF
        {
            Platform = TPF.TPFPlatform.PC,
            Encoding = 1,
            Flag2 = 3,
            Compression = DCX.Type.None
        };
        var seenTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool isLowLod = string.Equals(lodSuffix, "l", StringComparison.OrdinalIgnoreCase);
        bool isHighLod = string.Equals(lodSuffix, "h", StringComparison.OrdinalIgnoreCase);

        if (tpfs != null)
        {
            foreach (var (_, srcTpf) in tpfs)
            {
                if (srcTpf?.Textures == null)
                    continue;
                foreach (var tex in srcTpf.Textures)
                {
                    if (tex == null || string.IsNullOrWhiteSpace(tex.Name))
                        continue;

                    string outName = tex.Name;
                    if (isLowLod && !outName.EndsWith("_l", StringComparison.OrdinalIgnoreCase))
                        outName += "_l";
                    else if (isHighLod && outName.Length > 2 && outName.EndsWith("_l", StringComparison.OrdinalIgnoreCase))
                        outName = outName[..^2];

                    if (!seenTex.Add(outName))
                        continue;

                    merged.Textures.Add(new TPF.Texture(TPF.TPFPlatform.PC)
                    {
                        Name = outName,
                        Format = tex.Format,
                        Type = tex.Type,
                        Mipmaps = tex.Mipmaps,
                        Flags1 = tex.Flags1,
                        Bytes = tex.Bytes,
                        Header = tex.Header,
                        FloatStruct = tex.FloatStruct
                    });
                }
            }
        }

        var suffix = string.IsNullOrWhiteSpace(lodSuffix) ? "" : $"_{lodSuffix}";
        bnd.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            100,
            $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\{dstChr}{suffix}.tpf",
            merged.Write())
        {
            CompressionType = DCX.Type.None
        });

        return bnd.Write();
    }

    public static ERAssetPortResult PortStaticAssetAsErAeg(
        ProjectEntry erProject,
        ERPortSourceGame sourceGame,
        byte[] sourceBinderBytes,
        string targetAegId,
        bool bakeCollision = true,
        ERWorldCreatorConstants.ERCollisionSurfacePreset surfacePreset = null)
    {
        var result = new ERAssetPortResult();
        if (erProject?.VFS?.ProjectFS == null)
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
        if (!normAeg.StartsWith("aeg", StringComparison.Ordinal) || normAeg.Length < 10)
        {
            result.Error = "Target AEG ID must match 'aegXXX_XXX' (e.g., aeg950_001).";
            return result;
        }

        surfacePreset ??= ERWorldCreatorConstants.CollisionSurfacePresets[0];

        try
        {
            FLVER2 sourceFlver = null;
            using (var srcBnd = BND4.Read(sourceBinderBytes))
            {
                var flverFile = srcBnd.Files.FirstOrDefault(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
                if (flverFile == null)
                {
                    result.Error = "No .flver mesh found inside the source binder.";
                    return result;
                }
                sourceFlver = FLVER2.Read(flverFile.Bytes.ToArray());
            }

            var erFlver = ConvertFlverToEldenRing(sourceFlver, sourceGame, isSkinnedCharacter: false, out var notes);
            result.Notes.AddRange(notes);

            var materialBank = erProject.Handler?.MaterialData?.PrimaryBank;
            result.RemappedMaterialCount = RemapMaterialsToEldenRing(erFlver, sourceGame, isCharacter: false, materialBank, result.Notes);
            result.ConvertedMeshCount = erFlver.Meshes.Count;

            var tpfs = ExtractAndNormalizeTpfsFromBinder(sourceBinderBytes, out int texCount);
            result.RepackedTextureCount = texCount;

            // Pack ER .geombnd.dcx containing converted FLVER2 + repacked PC TPF(s)
            var upper = normAeg.ToUpperInvariant();
            var group = upper.Length >= 6 ? upper[..6] : upper;
            var geomBnd = new BND4
            {
                Version = ERWorldCreatorConstants.ErBinderVersion,
                Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                Unicode = true,
                Extended = 4,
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

            for (int i = 0; i < tpfs.Count; i++)
            {
                var (_, tpf) = tpfs[i];
                geomBnd.Files.Add(new BinderFile(
                    Binder.FileFlags.Flag1,
                    100 + i,
                    $@"N:\GR\data\INTERROOT_win64\asset\aeg\{group}\{upper}\tex\{upper}_{(i == 0 ? "" : i.ToString())}.tpf".Replace("_.tpf", ".tpf"),
                    tpf.Write())
                {
                    CompressionType = DCX.Type.None
                });
            }

            var geomVfs = ERWorldCreatorConstants.GetAssetGeomBndVfsPath(normAeg);
            erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(geomVfs), geomBnd.Write());
            ERCustomShapeBuilder.RegisterAssetLocatorEntry(erProject.Locator.AssetFiles, geomVfs, normAeg, "geombnd");

            result.TargetAegId = upper;
            result.GeomBndVfsPath = geomVfs;

            if (bakeCollision)
            {
                var extracted = ERHavokCollisionBuilder.ExtractFromFlver2(
                    erFlver,
                    Matrix4x4.Identity,
                    surfacePreset.HitMaterialId,
                    flipWinding: true);

                if (extracted.TriangleCount > 0)
                {
                    var hiDoc = ERHavokCollisionBuilder.BuildStandaloneErDocument(
                        extracted.Vertices, extracted.Indices, extracted.TriangleMaterials,
                        $"{upper}_h", surfacePreset.HitMaterialId);
                    var loDoc = ERHavokCollisionBuilder.BuildStandaloneErDocument(
                        extracted.Vertices, extracted.Indices, extracted.TriangleMaterials,
                        $"{upper}_l", surfacePreset.HitMaterialId);

                    var hiVfs = ERWorldCreatorConstants.GetAssetGeomHkxBndVfsPath(normAeg, "h");
                    var loVfs = ERWorldCreatorConstants.GetAssetGeomHkxBndVfsPath(normAeg, "l");

                    erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(hiVfs),
                        ERHavokCollisionBuilder.PackAssetGeomHkxBnd(normAeg, hiDoc, "h"));
                    erProject.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(loVfs),
                        ERHavokCollisionBuilder.PackAssetGeomHkxBnd(normAeg, loDoc, "l"));

                    ERCustomShapeBuilder.RegisterAssetLocatorEntry(erProject.Locator.HavokAssetFiles, hiVfs, $"{normAeg}_h", "geomhkxbnd");
                    ERCustomShapeBuilder.RegisterAssetLocatorEntry(erProject.Locator.HavokAssetFiles, loVfs, $"{normAeg}_l", "geomhkxbnd");

                    result.GeomHkxHiVfsPath = hiVfs;
                    result.GeomHkxLoVfsPath = loVfs;
                    result.CollisionTriangleCount = extracted.TriangleCount;
                }
                else
                {
                    result.Warnings.Add("Converted FLVER2 produced 0 collision triangles; skipped .geomhkxbnd.dcx baking.");
                }
            }

            InvalidateAndRefreshAssetVisuals(erProject, normAeg, upper, result.GeomHkxHiVfsPath, result.GeomHkxLoVfsPath);

            result.Success = true;
            result.Summary = $"Ported {sourceGame} asset -> {upper} | Meshes={result.ConvertedMeshCount} | Mats={result.RemappedMaterialCount} | Textures={result.RepackedTextureCount} | ColTris={result.CollisionTriangleCount}";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"Static asset port failed: {ex.Message}";
            Smithbox.LogError(typeof(ERCrossGameFlverMaterialConverter), result.Error, ex);
            return result;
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
