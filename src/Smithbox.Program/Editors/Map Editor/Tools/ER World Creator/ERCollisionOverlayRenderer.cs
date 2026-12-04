using Havok.hk2018;
using Havok.Shared;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using System.Text;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>
/// Viewport overlay rendering Elden Ring Havok 2018 collision bounding volumes
/// (hknpCompressedMeshShapeTree domain, section AABBs, and optional SIMD tree AABBs)
/// plus edge-wireframe overlay fallback (M1.8).
/// </summary>
public sealed class ERCollisionOverlayRenderer
{
    public bool ShowBoundingVolumes { get; set; }
    public bool ShowSimdTreeBounds { get; set; }
    public bool ShowEdgeWireframeOverlay { get; set; }
    public bool SelectedCollisionOnly { get; set; } = true;

    public const int OverlapFrames = 2;

    private readonly List<(DebugPrimitiveRenderableProxy Proxy, Action Release)> Shown = new();
    private List<(DebugPrimitiveRenderableProxy Proxy, Action Release)> Pending;
    private int PendingShownFrames;
    private string LastStateKey = "";

    public void Update(MapEditorView view)
    {
        if (view?.Project == null || view.Project.Descriptor.ProjectType is not ProjectType.ER)
        {
            Clear();
            return;
        }

        if (!ShowBoundingVolumes && !ShowSimdTreeBounds && !ShowEdgeWireframeOverlay)
        {
            Clear();
            return;
        }

        var scene = view.Universe?.GetCurrentScene();
        var map = view.Selection?.SelectedMapContainer;
        if (scene == null || map == null)
        {
            Clear();
            return;
        }

        AdvancePending();

        var targets = GatherCollisionEntities(view, map);
        var stateKey = BuildStateKey(map, targets);
        if (stateKey == LastStateKey)
            return;

        LastStateKey = stateKey;
        RebuildOverlay(view, scene, targets);
    }

    public void Invalidate()
    {
        LastStateKey = "";
    }

    public void Clear()
    {
        LastStateKey = "";
        Release(Shown);

        if (Pending != null)
        {
            Release(Pending);
            Pending = null;
        }

        PendingShownFrames = 0;
    }

    private void AdvancePending()
    {
        if (Pending == null)
            return;

        if (PendingShownFrames >= OverlapFrames)
        {
            Release(Shown);
            Shown.AddRange(Pending);
            Pending = null;
            PendingShownFrames = 0;
        }
        else if (PendingShownFrames > 0 || Pending.All(p => p.Proxy.IsRenderableConstructed))
        {
            foreach (var (proxy, _) in Pending)
            {
                if (!proxy.Visible)
                    proxy.Visible = true;
            }

            PendingShownFrames++;
        }
    }

    private List<MsbEntity> GatherCollisionEntities(MapEditorView view, MapContainer map)
    {
        var allCollisions = map.Objects
            .OfType<MsbEntity>()
            .Where(EntityHelper.IsPartCollision)
            .ToList();

        if (!SelectedCollisionOnly)
            return allCollisions;

        var selectedCollisions = view.ViewportSelection
            .GetFilteredSelection<MsbEntity>(e => EntityHelper.IsPartCollision(e) && e.MapID == map.Name)
            .ToList();

        if (selectedCollisions.Count == 0)
        {
            var selectedModelSuffixes = view.ViewportSelection
                .GetFilteredSelection<MsbEntity>(e => EntityHelper.IsPartMapPiece(e) && e.MapID == map.Name)
                .Select(ERHavokCollisionBuilder.ResolvePartModelName)
                .Where(m => !string.IsNullOrEmpty(m) && m.Length >= 2)
                .Select(m => m.Substring(1))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (selectedModelSuffixes.Count > 0)
            {
                selectedCollisions = allCollisions
                    .Where(c =>
                    {
                        var colModel = ERHavokCollisionBuilder.ResolvePartModelName(c);
                        return !string.IsNullOrEmpty(colModel) && colModel.Length >= 2 &&
                               selectedModelSuffixes.Contains(colModel.Substring(1));
                    })
                    .ToList();
            }
        }

        return selectedCollisions.Count > 0 ? selectedCollisions : allCollisions;
    }

    private string BuildStateKey(MapContainer map, List<MsbEntity> targets)
    {
        var sb = new StringBuilder();
        sb.Append(map.Name)
          .Append('|').Append(ShowBoundingVolumes)
          .Append('|').Append(ShowSimdTreeBounds)
          .Append('|').Append(ShowEdgeWireframeOverlay)
          .Append('|').Append(SelectedCollisionOnly)
          .Append('|').Append(CFG.Current.MapEditor_Display_High_Collision)
          .Append('|').Append(CFG.Current.MapEditor_Display_Low_Collision)
          .Append('|').Append(targets.Count);

        foreach (var t in targets)
        {
            var tr = t.GetWorldMatrix().Translation;
            sb.Append('|').Append(t.Name)
              .Append(':').Append(ERHavokCollisionBuilder.ResolvePartModelName(t))
              .Append(':').Append(MathF.Round(tr.X, 3))
              .Append(',').Append(MathF.Round(tr.Y, 3))
              .Append(',').Append(MathF.Round(tr.Z, 3));
        }

        return sb.ToString();
    }

    private void RebuildOverlay(MapEditorView view, RenderScene scene, List<MsbEntity> targets)
    {
        if (Pending != null)
        {
            Release(Pending);
            Pending = null;
        }

        var rootBoxLines = new List<(Vector3 A, Vector3 B)>();
        var sectionBoxLines = new List<(Vector3 A, Vector3 B)>();
        var simdBoxLines = new List<(Vector3 A, Vector3 B)>();
        var wireframeLines = new List<(Vector3 A, Vector3 B)>();

        var layerPrefix = CFG.Current.MapEditor_Display_Low_Collision || !CFG.Current.MapEditor_Display_High_Collision
            ? "l"
            : "h";

        foreach (var entity in targets)
        {
            var modelName = ERHavokCollisionBuilder.ResolvePartModelName(entity);
            if (string.IsNullOrEmpty(modelName) || modelName.Length < 2)
                continue;

            var fileName = $"{layerPrefix}{entity.MapID.Substring(1)}_{modelName.Substring(1)}.hkx.dcx";
            var doc = view.HavokCollisionBank.PeekEditableDocument(fileName)
                ?? view.HavokCollisionBank.GetEditableDocument(fileName);

            if (doc == null)
                continue;

            var world = entity.GetWorldMatrix();

            foreach (var body in CollisionGeometry.Bodies(doc.Objects))
            {
                var bodyWorld = CollisionGeometry.BodyTransform(body) * world;

                if (body.Shape is fsnpCustomParamCompressedMeshShape meshShape &&
                    meshShape.m_data is hknpCompressedMeshShapeData meshData)
                {
                    if (ShowBoundingVolumes && meshData.m_meshTree is { } tree)
                    {
                        AppendTransformedBox(rootBoxLines, AsVec3(tree.m_domain.m_min), AsVec3(tree.m_domain.m_max), bodyWorld);

                        if (tree.m_sections != null)
                        {
                            foreach (var section in tree.m_sections)
                                AppendTransformedBox(sectionBoxLines, AsVec3(section.m_domain.m_min), AsVec3(section.m_domain.m_max), bodyWorld);
                        }
                    }

                    if (ShowSimdTreeBounds && meshData.m_simdTree?.m_nodes != null)
                    {
                        foreach (var node in meshData.m_simdTree.m_nodes)
                        {
                            for (int lane = 0; lane < 4; lane++)
                            {
                                var min = new Vector3(
                                    GetLane(node.m_lx, lane),
                                    GetLane(node.m_ly, lane),
                                    GetLane(node.m_lz, lane));
                                var max = new Vector3(
                                    GetLane(node.m_hx, lane),
                                    GetLane(node.m_hy, lane),
                                    GetLane(node.m_hz, lane));

                                if (min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z && MathF.Abs(min.X) < 1e6f && MathF.Abs(max.X) < 1e6f)
                                    AppendTransformedBox(simdBoxLines, min, max, bodyWorld);
                            }
                        }
                    }
                }

                if (ShowEdgeWireframeOverlay)
                {
                    var tris = new List<Vector3>();
                    if (CollisionGeometry.AppendTriangles(body.Shape, bodyWorld, tris))
                    {
                        for (int i = 0; i + 2 < tris.Count; i += 3)
                        {
                            wireframeLines.Add((tris[i], tris[i + 1]));
                            wireframeLines.Add((tris[i + 1], tris[i + 2]));
                            wireframeLines.Add((tris[i + 2], tris[i]));
                        }
                    }
                }
            }
        }

        var built = new List<(DebugPrimitiveRenderableProxy Proxy, Action Release)>();
        void AddLines(List<(Vector3 A, Vector3 B)> lines, Color color)
        {
            if (lines.Count == 0)
                return;

            foreach (var chunk in lines.Chunk(DbgPrimLineBatch.MaxLines))
            {
                var prim = new DbgPrimLineBatch(chunk);
                var proxy = new DebugPrimitiveRenderableProxy(scene.OpaqueRenderables, prim)
                {
                    Pickable = false,
                    Visible = false,
                    BaseColor = color,
                    HighlightedColor = color,
                    RenderOverlay = true
                };
                built.Add((proxy, prim.Release));
            }
        }

        AddLines(rootBoxLines, Color.FromArgb(255, 0, 235, 255));
        AddLines(sectionBoxLines, Color.FromArgb(255, 255, 210, 40));
        AddLines(simdBoxLines, Color.FromArgb(255, 255, 110, 220));
        AddLines(wireframeLines, Color.FromArgb(255, 110, 255, 140));

        if (built.Count == 0)
        {
            Release(Shown);
            PendingShownFrames = 0;
            return;
        }

        Pending = built;
        PendingShownFrames = 0;
    }

    private static float GetLane(Vector4 v, int lane) => lane switch
    {
        0 => v.X,
        1 => v.Y,
        2 => v.Z,
        _ => v.W
    };

    private static void AppendTransformedBox(List<(Vector3 A, Vector3 B)> lines, Vector3 min, Vector3 max, Matrix4x4 transform)
    {
        if (!float.IsFinite(min.X) || !float.IsFinite(max.X) || min.X > max.X + 1e-3f)
            return;

        Vector3 T(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), transform);

        var c000 = T(min.X, min.Y, min.Z);
        var c100 = T(max.X, min.Y, min.Z);
        var c110 = T(max.X, max.Y, min.Z);
        var c010 = T(min.X, max.Y, min.Z);

        var c001 = T(min.X, min.Y, max.Z);
        var c101 = T(max.X, min.Y, max.Z);
        var c111 = T(max.X, max.Y, max.Z);
        var c011 = T(min.X, max.Y, max.Z);

        lines.Add((c000, c100));
        lines.Add((c100, c101));
        lines.Add((c101, c001));
        lines.Add((c001, c000));

        lines.Add((c010, c110));
        lines.Add((c110, c111));
        lines.Add((c111, c011));
        lines.Add((c011, c010));

        lines.Add((c000, c010));
        lines.Add((c100, c110));
        lines.Add((c101, c111));
        lines.Add((c001, c011));
    }

    private static Vector3 AsVec3(Vector4 v) => new(v.X, v.Y, v.Z);

    private static void Release(List<(DebugPrimitiveRenderableProxy Proxy, Action Release)> parts)
    {
        foreach (var (proxy, release) in parts)
        {
            proxy.Dispose();
            release();
        }

        parts.Clear();
    }
}
