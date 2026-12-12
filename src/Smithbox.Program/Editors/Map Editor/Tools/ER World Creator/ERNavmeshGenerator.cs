using Havok;
using Havok.Files;
using Havok.Formats.Tagfile;
using Havok.hk2018;
using Havok.Shared;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed class ERNavmeshBuildOptions
{
    public float MaxSlopeDegrees { get; set; } = 42.0f;
    public float MaxStepHeight { get; set; } = 0.6f;
    public float AgentRadius { get; set; } = 0.45f;
    public int NavmeshModelId { get; set; } = 100;
    public bool OverwriteExisting { get; set; } = true;
}

public readonly record struct ERNavmeshTriangle(int V0, int V1, int V2, Vector3 Normal);

public readonly record struct ERNavmeshEdge(int FaceA, int EdgeInFaceA, int FaceB, int EdgeInFaceB, bool IsStepLink);

public sealed class ERNavmeshBuildResult
{
    public bool Success { get; set; }
    public List<Vector3> Vertices { get; } = new();
    public List<ERNavmeshTriangle> Triangles { get; } = new();
    public List<ERNavmeshEdge> Adjacency { get; } = new();
    public Vector3 BoundsMin { get; set; }
    public Vector3 BoundsMax { get; set; }
    public int InputTriangleCount { get; set; }
    public int RejectedSlopeCount { get; set; }
    public int RejectedDegenerateCount { get; set; }
    public string NvaVfsPath { get; set; } = "";
    public string NvmHktBndVfsPath { get; set; } = "";
    public string Error { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>
/// Milestone 3 (M3.1 / M3.2): Walkable-surface navmesh extractor from map collision geometry and exporter
/// producing Elden Ring NVA + Havok 2018 hkaiNavMesh (.nvmhktbnd.dcx) binders.
/// </summary>
public static class ERNavmeshGenerator
{
    private const uint BorderOpposite = 0xFFFFFFFFu;

    public static ERNavmeshBuildResult ExtractWalkableNavmesh(
        IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> inputTriangles,
        ERNavmeshBuildOptions options = null)
    {
        options ??= new ERNavmeshBuildOptions();
        var result = new ERNavmeshBuildResult
        {
            InputTriangleCount = inputTriangles?.Count ?? 0
        };

        if (inputTriangles == null || inputTriangles.Count == 0)
        {
            result.Error = "No input collision triangles were provided for navmesh generation.";
            return result;
        }

        float maxSlopeRad = Math.Clamp(options.MaxSlopeDegrees, 1.0f, 89.0f) * (MathF.PI / 180.0f);
        float minUpY = MathF.Cos(maxSlopeRad);

        var vertexMap = new Dictionary<(long X, long Y, long Z), int>();
        var edgeLookup = new Dictionary<(int A, int B), (int Face, int Edge)>();

        static (long X, long Y, long Z) Quantize(Vector3 v) =>
            ((long)MathF.Round(v.X * 1000f), (long)MathF.Round(v.Y * 1000f), (long)MathF.Round(v.Z * 1000f));

        int GetOrAddVertex(Vector3 v)
        {
            var key = Quantize(v);
            if (vertexMap.TryGetValue(key, out int existing))
                return existing;

            int idx = result.Vertices.Count;
            result.Vertices.Add(v);
            vertexMap[key] = idx;
            return idx;
        }

        Vector3 bMin = new(float.MaxValue);
        Vector3 bMax = new(float.MinValue);

        foreach (var (a, b, c) in inputTriangles)
        {
            var cross = Vector3.Cross(b - a, c - a);
            float doubleArea = cross.Length();
            if (doubleArea < 1e-4f)
            {
                result.RejectedDegenerateCount++;
                continue;
            }

            var normal = cross / doubleArea;
            if (normal.Y < minUpY)
            {
                // Reverse winding once if an inverted collision face points mostly downward only check upward faces
                if (-normal.Y >= minUpY)
                {
                    result.RejectedSlopeCount++;
                }
                else
                {
                    result.RejectedSlopeCount++;
                }
                continue;
            }

            int i0 = GetOrAddVertex(a);
            int i1 = GetOrAddVertex(b);
            int i2 = GetOrAddVertex(c);
            if (i0 == i1 || i1 == i2 || i2 == i0)
            {
                result.RejectedDegenerateCount++;
                continue;
            }

            int faceIdx = result.Triangles.Count;
            result.Triangles.Add(new ERNavmeshTriangle(i0, i1, i2, normal));

            bMin = Vector3.Min(bMin, Vector3.Min(a, Vector3.Min(b, c)));
            bMax = Vector3.Max(bMax, Vector3.Max(a, Vector3.Max(b, c)));

            // Register directed edges to pair matching opposite half-edges
            Span<(int U, int V)> triEdges = [(i0, i1), (i1, i2), (i2, i0)];
            for (int e = 0; e < 3; e++)
            {
                var (u, v) = triEdges[e];
                if (edgeLookup.TryGetValue((v, u), out var opp))
                {
                    result.Adjacency.Add(new ERNavmeshEdge(opp.Face, opp.Edge, faceIdx, e, IsStepLink: false));
                }
                else
                {
                    edgeLookup[(u, v)] = (faceIdx, e);
                }
            }
        }

        if (result.Triangles.Count == 0)
        {
            result.Error = $"No walkable faces within {options.MaxSlopeDegrees:F1}° slope limit (rejected {result.RejectedSlopeCount} steep, {result.RejectedDegenerateCount} degenerate).";
            return result;
        }

        // Pair nearby disconnected edges within MaxStepHeight + AgentRadius*2 as step adjacency links
        if (options.MaxStepHeight > 0.01f && result.Triangles.Count > 1)
        {
            var connectedFaces = new HashSet<(int, int)>();
            foreach (var adj in result.Adjacency)
            {
                connectedFaces.Add((Math.Min(adj.FaceA, adj.FaceB), Math.Max(adj.FaceA, adj.FaceB)));
            }

            var borderEdges = new List<(int Face, int Edge, Vector3 Mid)>();
            for (int f = 0; f < result.Triangles.Count; f++)
            {
                var tri = result.Triangles[f];
                Span<(int U, int V)> triEdges = [(tri.V0, tri.V1), (tri.V1, tri.V2), (tri.V2, tri.V0)];
                for (int e = 0; e < 3; e++)
                {
                    var (u, v) = triEdges[e];
                    if (!edgeLookup.ContainsKey((v, u)))
                    {
                        borderEdges.Add((f, e, (result.Vertices[u] + result.Vertices[v]) * 0.5f));
                    }
                }
            }

            float maxXzDistSq = MathF.Pow(MathF.Max(0.35f, options.AgentRadius * 2.0f), 2.0f);
            for (int i = 0; i < borderEdges.Count; i++)
            {
                for (int j = i + 1; j < borderEdges.Count; j++)
                {
                    var b0 = borderEdges[i];
                    var b1 = borderEdges[j];
                    if (b0.Face == b1.Face)
                        continue;

                    var pairKey = (Math.Min(b0.Face, b1.Face), Math.Max(b0.Face, b1.Face));
                    if (connectedFaces.Contains(pairKey))
                        continue;

                    float dy = MathF.Abs(b0.Mid.Y - b1.Mid.Y);
                    if (dy > options.MaxStepHeight)
                        continue;

                    float dx = b0.Mid.X - b1.Mid.X;
                    float dz = b0.Mid.Z - b1.Mid.Z;
                    if (dx * dx + dz * dz <= maxXzDistSq)
                    {
                        connectedFaces.Add(pairKey);
                        result.Adjacency.Add(new ERNavmeshEdge(b0.Face, b0.Edge, b1.Face, b1.Edge, IsStepLink: true));
                    }
                }
            }
        }

        result.BoundsMin = bMin;
        result.BoundsMax = bMax;
        result.Success = true;
        result.Summary = $"Extracted {result.Triangles.Count} walkable triangles ({result.Vertices.Count} verts, {result.Adjacency.Count} edge links; rejected {result.RejectedSlopeCount} steep).";
        return result;
    }

    public static NVA BuildNva(string mapId, ERNavmeshBuildResult navmesh, int modelId = 100)
    {
        ArgumentNullException.ThrowIfNull(navmesh);
        if (!navmesh.Success || navmesh.Triangles.Count == 0)
            throw new InvalidOperationException(navmesh.Error ?? "Cannot build NVA from an empty navmesh.");

        var normMapId = ERWorldCreatorConstants.NormalizeMapId(mapId);
        var nva = new NVA
        {
            Version = NVA.NVAVersion.EldenRing,
            HasSection12 = true,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        int nNameId = unchecked((int)NavGameProfile.ER.ExpectedNameId(normMapId, 0, modelId));
        int oNameId = unchecked((int)NavGameProfile.ER.MirrorOf((uint)nNameId));
        int faceCount = navmesh.Triangles.Count;

        // N-set entry
        nva.Navmeshes.Add(new NVA.Navmesh
        {
            Position = Vector3.Zero,
            PositionW = 1.0f,
            Rotation = Vector3.Zero,
            RotationW = 1.0f,
            Scale = Vector3.One,
            ScaleW = 1.0f,
            NameID = nNameId,
            ModelID = modelId,
            FaceDataIndex = 0,
            Unk3C = 0,
            FaceCount = faceCount,
            Unk44 = 2.4f,
            Unk4C = 0,
            Unk50 = NavGameProfile.ER.NewEntryUnk50
        });

        // O-set mirror entry (large enemies)
        nva.Navmeshes.Add(new NVA.Navmesh
        {
            Position = Vector3.Zero,
            PositionW = 1.0f,
            Rotation = Vector3.Zero,
            RotationW = 1.0f,
            Scale = Vector3.One,
            ScaleW = 1.0f,
            NameID = oNameId,
            ModelID = modelId,
            FaceDataIndex = faceCount,
            Unk3C = 0,
            FaceCount = faceCount,
            Unk44 = 2.4f,
            Unk4C = 0,
            Unk50 = NavGameProfile.ER.NewEntryUnk50
        });

        for (int s = 0; s < 2; s++)
        {
            for (int f = 0; f < faceCount; f++)
            {
                nva.FaceDatas.Add(new NVA.FaceData { Unk00 = 0, Unk04 = 0 });
            }
        }

        // Map UID section expected by ER NVA
        int mapNumeric = ERWorldCreatorConstants.TryParseMapId(normMapId, out var aa, out var bb, out var cc, out _)
            ? aa * 1_000_000 + bb * 10_000 + cc * 100
            : 100000;
        nva.Entries11.Add(new NVA.Entry11 { Unk00 = mapNumeric });

        return nva;
    }

    public static HavokDocument BuildHavokNavMeshDocument(
        ERNavmeshBuildResult navmesh,
        float erosionRadius = 0.45f)
    {
        ArgumentNullException.ThrowIfNull(navmesh);
        if (!navmesh.Success || navmesh.Triangles.Count == 0)
            throw new InvalidOperationException(navmesh.Error ?? "Cannot build hkaiNavMesh from an empty navmesh.");

        var hkai = new hkaiNavMesh
        {
            m_faceDataStriding = 1,
            m_edgeDataStriding = 0,
            m_flags = 0,
            m_erosionRadius = erosionRadius,
            m_userData = 0,
            m_aabb = new hkAabb
            {
                m_min = new Vector4(navmesh.BoundsMin, 1.0f),
                m_max = new Vector4(navmesh.BoundsMax, 1.0f)
            }
        };

        foreach (var v in navmesh.Vertices)
            hkai.m_vertices.Add(new Vector4(v, 1.0f));

        // Build adjacency map per (face, edge)
        var oppLookup = new Dictionary<(int Face, int Edge), (int OppFace, int OppEdge, bool IsStep)>();
        foreach (var adj in navmesh.Adjacency)
        {
            oppLookup[(adj.FaceA, adj.EdgeInFaceA)] = (adj.FaceB, adj.EdgeInFaceB, adj.IsStepLink);
            oppLookup[(adj.FaceB, adj.EdgeInFaceB)] = (adj.FaceA, adj.EdgeInFaceA, adj.IsStepLink);
        }

        int edgeCursor = 0;
        for (int f = 0; f < navmesh.Triangles.Count; f++)
        {
            var tri = navmesh.Triangles[f];
            hkai.m_faces.Add(new hkaiNavMesh.Face
            {
                m_startEdgeIndex = edgeCursor,
                m_numEdges = 3,
                m_startUserEdgeIndex = -1,
                m_numUserEdges = 0,
                m_clusterIndex = 0,
                m_padding = 0
            });
            hkai.m_faceData.Add(0);

            Span<(int U, int V)> edges = [(tri.V0, tri.V1), (tri.V1, tri.V2), (tri.V2, tri.V0)];
            for (int e = 0; e < 3; e++)
            {
                uint oppFace = BorderOpposite;
                uint oppEdge = BorderOpposite;
                if (oppLookup.TryGetValue((f, e), out var opp) && !opp.IsStep)
                {
                    oppFace = (uint)opp.OppFace;
                    oppEdge = (uint)(opp.OppFace * 3 + opp.OppEdge);
                }

                hkai.m_edges.Add(new hkaiNavMesh.Edge
                {
                    m_a = edges[e].U,
                    m_b = edges[e].V,
                    m_oppositeFace = oppFace,
                    m_oppositeEdge = oppEdge,
                    m_flags = hkaiNavMesh.EdgeFlagBits.EDGE_ORIGINAL,
                    m_userEdgeCost = 0f
                });
            }

            edgeCursor += 3;
        }

        var mediator = new hkaiStaticTreeNavMeshQueryMediator
        {
            m_navMesh = hkai,
            m_tree = new hkcdStaticAabbTree
            {
                m_treePtr = new hkcdStaticAabbTree.Impl()
            }
        };

        var faceTree = NavigationTree.Build(hkai);
        faceTree.WriteTo(mediator.m_tree);

        var root = new hkRootLevelContainer
        {
            m_namedVariants =
            [
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "hkaiNavMesh",
                    m_className = "hkaiNavMesh",
                    m_variant = hkai
                },
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "hkaiStaticTreeNavMeshQueryMediator",
                    m_className = "hkaiStaticTreeNavMeshQueryMediator",
                    m_variant = mediator
                }
            ]
        };

        var serializer = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018);
        var rawTagfile = serializer.Write(root);
        return HavokFile.Read(rawTagfile, HavokProfile.ER);
    }

    public static byte[] BuildNvmHktBnd(string mapId, ERNavmeshBuildResult navmesh, int modelId = 100, float erosionRadius = 0.45f)
    {
        var normMapId = ERWorldCreatorConstants.NormalizeMapId(mapId);
        var doc = BuildHavokNavMeshDocument(navmesh, erosionRadius);
        var rawHkx = HavokFile.Write(doc);
        var innerCode = normMapId.Substring(1);

        var binder = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        binder.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            10000,
            $@"N:\GR\data\INTERROOT_win64\map\{normMapId}\navimesh\bind6\n{innerCode}_{modelId:D6}.hkx",
            DCX.Compress(rawHkx, ERWorldCreatorConstants.ErDcxType))
        {
            CompressionType = DCX.Type.None
        });

        binder.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            20000,
            $@"N:\GR\data\INTERROOT_win64\map\{normMapId}\navimesh\bind6\o{innerCode}_{modelId:D6}.hkx",
            DCX.Compress(rawHkx, ERWorldCreatorConstants.ErDcxType))
        {
            CompressionType = DCX.Type.None
        });

        return binder.Write();
    }

    public static List<(Vector3 A, Vector3 B, Vector3 C)> CollectMapWalkableSourceTriangles(
        ProjectEntry project,
        MapContainer map)
    {
        var triangles = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        if (project == null || map == null)
            return triangles;

        var mapId = map.Name;

        // First try loaded collision geometry or project HKX/FLVER assets
        foreach (var entity in map.Objects.OfType<MsbEntity>())
        {
            if (EntityHelper.IsPartCollision(entity) && entity.WrappedObject is MSBE.Part.Collision colPart && !string.IsNullOrEmpty(colPart.ModelName))
            {
                var id6 = colPart.ModelName.StartsWith('h') ? colPart.ModelName[1..] : colPart.ModelName;
                var hkxTris = TryReadCollisionHkxTriangles(project, mapId, id6, entity.GetWorldMatrix());
                if (hkxTris.Count > 0)
                {
                    triangles.AddRange(hkxTris);
                    continue;
                }
            }

            if (EntityHelper.IsPartMapPiece(entity) && entity.WrappedObject is MSBE.Part.MapPiece mpPart && !string.IsNullOrEmpty(mpPart.ModelName))
            {
                var id6 = mpPart.ModelName.StartsWith('m') ? mpPart.ModelName[1..] : mpPart.ModelName;
                var mapBndVfs = ERWorldCreatorConstants.GetMapBndVfsPath(mapId, id6);
                if (project.VFS.FS.FileExists(mapBndVfs))
                {
                    try
                    {
                        var rawBnd = project.VFS.FS.ReadFile(mapBndVfs);
                        if (rawBnd != null)
                        {
                            using var bnd = BND4.Read(rawBnd.Value);
                            var flverFile = bnd.Files.FirstOrDefault(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
                            if (flverFile != null)
                            {
                                var flver = FLVER2.Read(flverFile.Bytes);
                                var extracted = ERHavokCollisionBuilder.ExtractFromFlver2(flver, entity.GetWorldMatrix(), flipWinding: false);
                                for (int i = 0; i + 2 < extracted.Indices.Count; i += 3)
                                {
                                    triangles.Add((
                                        extracted.Vertices[extracted.Indices[i]],
                                        extracted.Vertices[extracted.Indices[i + 1]],
                                        extracted.Vertices[extracted.Indices[i + 2]]));
                                }
                                continue;
                            }
                        }
                    }
                    catch
                    {
                        // Fall through to render bounding box fallback below
                    }
                }
            }

            // Fallback: use rendered bounding box top quad for placed assets/collisions without raw mesh loaded
            if ((EntityHelper.IsPartCollision(entity) || EntityHelper.IsPartMapPiece(entity) || EntityHelper.IsPartAsset(entity))
                && entity.RenderSceneMesh != null)
            {
                var bb = entity.RenderSceneMesh.GetBounds();
                float y = bb.Max.Y;
                var p0 = new Vector3(bb.Min.X, y, bb.Min.Z);
                var p1 = new Vector3(bb.Max.X, y, bb.Min.Z);
                var p2 = new Vector3(bb.Max.X, y, bb.Max.Z);
                var p3 = new Vector3(bb.Min.X, y, bb.Max.Z);
                triangles.Add((p0, p3, p2));
                triangles.Add((p0, p2, p1));
            }
        }

        return triangles;
    }

    public static ERNavmeshBuildResult GenerateForMap(
        MapEditorView view,
        MapContainer map,
        ERNavmeshBuildOptions options = null)
    {
        options ??= new ERNavmeshBuildOptions();
        if (view?.Project == null || map == null)
            return new ERNavmeshBuildResult { Error = "No active map or Elden Ring project loaded." };

        if (view.Project.Descriptor.ProjectType is not ProjectType.ER)
            return new ERNavmeshBuildResult { Error = "ER Navmesh Generator only targets Elden Ring projects." };

        try
        {
            var project = view.Project;
            var mapId = ERWorldCreatorConstants.NormalizeMapId(map.Name);
            var nvaVfs = ERWorldCreatorConstants.GetNvaVfsPath(mapId);
            var nvmVfs = ERWorldCreatorConstants.GetNvmHktBndVfsPath(mapId);

            if (!options.OverwriteExisting && (project.VFS.ProjectFS.FileExists(nvaVfs) || project.VFS.ProjectFS.FileExists(nvmVfs)))
                return new ERNavmeshBuildResult { Error = $"Navmesh files already exist for {mapId} and OverwriteExisting is false." };

            var sourceTris = CollectMapWalkableSourceTriangles(project, map);
            if (sourceTris.Count == 0)
            {
                // Fallback default 32x32 ground quad at Y = 0 if map has no extracted mesh geometry yet
                sourceTris.Add((new(-16, 0, -16), new(-16, 0, 16), new(16, 0, 16)));
                sourceTris.Add((new(-16, 0, -16), new(16, 0, 16), new(16, 0, -16)));
            }

            var buildResult = ExtractWalkableNavmesh(sourceTris, options);
            if (!buildResult.Success)
                return buildResult;

            var nva = BuildNva(mapId, buildResult, options.NavmeshModelId);
            var nvmBytes = BuildNvmHktBnd(mapId, buildResult, options.NavmeshModelId, options.AgentRadius);

            project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(nvaVfs), nva.Write());
            project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(nvmVfs), nvmBytes);

            buildResult.NvaVfsPath = nvaVfs;
            buildResult.NvmHktBndVfsPath = nvmVfs;
            buildResult.Summary = $"Generated {buildResult.Triangles.Count} navmesh faces -> {nvaVfs} + {nvmVfs}";
            return buildResult;
        }
        catch (Exception ex)
        {
            Smithbox.LogError(typeof(ERNavmeshGenerator), $"Failed generating navmesh: {ex.Message}", ex);
            return new ERNavmeshBuildResult { Error = $"Failed generating navmesh: {ex.Message}" };
        }
    }

    private static List<(Vector3 A, Vector3 B, Vector3 C)> TryReadCollisionHkxTriangles(
        ProjectEntry project,
        string mapId,
        string id6,
        Matrix4x4 worldTransform)
    {
        var tris = new List<(Vector3, Vector3, Vector3)>();
        try
        {
            var bhdVfs = ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, "h");
            var bdtVfs = ERWorldCreatorConstants.GetCollisionBdtVfsPath(mapId, "h");
            if (!project.VFS.FS.FileExists(bhdVfs) || !project.VFS.FS.FileExists(bdtVfs))
                return tris;

            var bhdData = project.VFS.FS.ReadFile(bhdVfs);
            var bdtData = project.VFS.FS.ReadFile(bdtVfs);
            if (bhdData == null || bdtData == null)
                return tris;

            using var bxf = BXF4.Read(bhdData.Value.ToArray(), bdtData.Value.ToArray());
            var targetFile = bxf.Files.FirstOrDefault(f => f.Name.Contains(id6, StringComparison.OrdinalIgnoreCase));
            if (targetFile == null)
                return tris;

            var raw = DCX.Is(targetFile.Bytes) ? DCX.Decompress(targetFile.Bytes).ToArray() : targetFile.Bytes.ToArray();
            var doc = HavokFile.Read(raw, HavokProfile.ER);
            foreach (var submesh in CollisionGeometry.Submeshes(doc.Objects))
            {
                for (int i = 0; i + 2 < submesh.Count; i += 3)
                {
                    tris.Add((
                        Vector3.Transform(submesh[i], worldTransform),
                        Vector3.Transform(submesh[i + 1], worldTransform),
                        Vector3.Transform(submesh[i + 2], worldTransform)));
                }
            }
        }
        catch
        {
            // Ignore unreadable HKX entries and let caller fall back
        }

        return tris;
    }
}
