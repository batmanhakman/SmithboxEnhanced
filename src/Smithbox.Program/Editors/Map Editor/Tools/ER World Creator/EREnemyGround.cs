using SoulsFormats;
using StudioCore.Editors.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Veldrid.Utilities;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>A standing surface and the separate MSB collision part that streams the enemy.</summary>
public sealed record EREnemyGround(string Collision, Vector3 Position, string Surface)
{
    public sealed record Mesh(MSBE.Part Part, Matrix4x4 World, List<Vector3> Triangles);

    public static void VerifyPlacement(MSBE saved, MSBE.Part.Enemy expected)
    {
        var actual = saved.Parts.Enemies.SingleOrDefault(p => p.Name == expected.Name);
        if (actual == null || actual.EntityID is 0 or uint.MaxValue || actual.EntityID != expected.EntityID ||
            actual.NPCParamID <= 0 || actual.ThinkParamID <= 0 ||
            actual.ModelName != expected.ModelName || actual.NPCParamID != expected.NPCParamID ||
            actual.ThinkParamID != expected.ThinkParamID || actual.Position != expected.Position ||
            actual.CollisionPartName != expected.CollisionPartName ||
            !saved.Parts.Collisions.Any(p => p.Name == actual.CollisionPartName && IsSolid(p)) ||
            !saved.Models.Enemies.Any(m => m.Name == actual.ModelName) ||
            saved.Parts.GetEntries().Count(p => p.EntityID == actual.EntityID) != 1)
            throw new InvalidDataException($"Check the saved model, collision, position and IDs for {expected.Name}.");
    }

    // The camera, cursor and collision meshes are in world space. MSBE positions are map-local.
    public static EREnemyGround Resolve(Matrix4x4 mapWorld, Vector3 worldPoint, Ray? cursor,
        Func<Ray, IEnumerable<Mesh>> candidates, IEnumerable<string> solidNames, bool keepPosition = false)
    {
        if (!Matrix4x4.Invert(mapWorld, out var toMap))
            throw new InvalidOperationException("The active map has a non-invertible transform.");

        if (cursor is Ray pick)
        {
            var picked = Cast(pick, candidates(pick), 10000f);
            if (picked.Floor == null || picked.NormalY < 0.5f)
                throw new InvalidOperationException("Drop the enemy on a solid floor in the active map.");
            worldPoint = pick.Origin + pick.Direction * picked.Distance;
        }

        // A little headroom catches an orb just inside the floor without selecting a higher storey.
        var down = new Ray(worldPoint + Vector3.UnitY * 0.35f, -Vector3.UnitY);
        var hit = Cast(down, candidates(down), 32f);
        if (hit.Floor == null || hit.NormalY < 0.5f)
            throw new InvalidOperationException("No walkable collision under the placement. Aim at solid ground in the active map.");

        var owner = hit.MapFloor;
        if (hit.Floor is MSBE.Part.Asset asset)
        {
            // A stair or bridge can stand well above the actual map collision. Keep its height.
            // Use the asset's collision links in ER priority order (slot 5 before slot 4).
            var links = asset.PartNames ?? [];
            owner = links.Skip(4).Take(2).Reverse().FirstOrDefault(name =>
                !string.IsNullOrEmpty(name) && solidNames.Contains(name)) ?? owner;
        }
        if (string.IsNullOrEmpty(owner))
            throw new InvalidOperationException("The surface has no solid map collision to load this enemy. Choose another location.");

        var point = keepPosition ? worldPoint : down.Origin - Vector3.UnitY * (hit.Distance - 0.05f);
        return new EREnemyGround(owner, Vector3.Transform(point, toMap), hit.Floor.Name);
    }

    private static (MSBE.Part Floor, string MapFloor, float Distance, float NormalY) Cast(
        Ray ray, IEnumerable<Mesh> candidates, float limit)
    {
        MSBE.Part floor = null;
        string mapFloor = null;
        float best = limit, mapBest = limit, normalY = 0;
        foreach (var (part, world, triangles) in candidates)
        {
            if (part is MSBE.Part.Collision col && !IsSolid(col)) continue;
            if (!Matrix4x4.Invert(world, out var inverse)) continue;
            var origin = Vector3.Transform(ray.Origin, inverse);
            // Do not normalize after transforming. Distances must compare in the original ray's units.
            var direction = Vector3.TransformNormal(ray.Direction, inverse);
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                var a = triangles[i];
                var b = triangles[i + 1];
                var c = triangles[i + 2];
                if (!FirstPersonTriangleTree.RayTriangle(origin, direction, a, b, c, out float d)
                    || !float.IsFinite(d) || d >= mapBest) continue;
                if (part is MSBE.Part.Collision)
                {
                    mapFloor = part.Name;
                    mapBest = d;
                }
                if (d >= best) continue;
                best = d;
                floor = part;
                var u = Vector3.TransformNormal(b - a, world);
                var v = Vector3.TransformNormal(c - a, world);
                normalY = MathF.Abs(Vector3.Normalize(Vector3.Cross(u, v)).Y);
            }
        }
        return (floor, mapFloor, best, normalY);
    }

    private static bool IsSolid(MSBE.Part.Collision part) =>
        FirstPersonCollisionReader.IsPlayerHitFilter("ER", part.HitFilterID) || part.HitFilterID == 1;

    internal static EREnemyGround Find(MapEditorView view, MapContainer map, Vector3 position,
        bool worldSpace, Ray? cursor = null, bool keepPosition = false)
    {
        if (map?.LoadState != MapContentLoadState.Loaded || view.Selection.GetMapContainerFromMapID(map.Name) != map)
            throw new InvalidOperationException("Select and fully load the target map before placing a ported enemy.");

        var mapWorld = map.RootObject.GetWorldMatrix();
        var meshes = new Dictionary<string, List<Vector3>>(StringComparer.OrdinalIgnoreCase);
        var binders = new Dictionary<string, FirstPersonCollisionReader.MapBinder>();
        var entities = map.Objects.OfType<MsbEntity>().ToArray();
        var solids = entities.Select(e => e.WrappedObject).OfType<MSBE.Part.Collision>()
            .Where(IsSolid).Select(c => c.Name).ToHashSet();
        byte[] Read(string path) => view.Project.VFS.FS.ReadFile(path)?.ToArray();

        List<Vector3> ReadTriangles(MSBE.Part part)
        {
            if (part is MSBE.Part.Asset)
            {
                // Missing collision is normal for decorative props. Check before invoking
                // the reader so a Debug build does not log warnings for every candidate.
                foreach (var layer in new[] { "l", "h" })
                {
                    var path = ERWorldCreatorConstants.GetAssetGeomHkxBndVfsPath(part.ModelName, layer);
                    if (!view.Project.VFS.FS.FileExists(path)) continue;
                    var asset = FirstPersonCollisionReader.ReadAssetTriangles(Read, "ER", path,
                        [$"{part.ModelName}_{layer}", part.ModelName]);
                    if (asset?.Count > 0) return asset;
                }
                return null;
            }

            foreach (var layer in new[] { "l", "h" })
            {
                var key = FirstPersonCollisionReader.MapCollisionSource("ER", map.Name, part.ModelName, layer).Entry;
                var document = view.HavokCollisionBank?.PeekEditableDocument(key + ".hkx.dcx");
                if (document != null)
                    return FirstPersonCollisionReader.TrianglesOf(document, key);
                if (!binders.TryGetValue(layer, out var binder))
                    binders[layer] = binder = FirstPersonCollisionReader.MapBinder.Read(Read, "ER", map.Name, layer);
                var mesh = binder?.ReadTriangles(key);
                if (mesh?.Count > 0) return mesh;
            }
            return null;
        }

        IEnumerable<Mesh> Candidates(Ray ray)
        {
            foreach (var entity in entities)
            {
                if (entity.WrappedObject is not MSBE.Part part || string.IsNullOrEmpty(part.ModelName)) continue;
                if (part is MSBE.Part.Collision collision)
                {
                    if (!IsSolid(collision)) continue;
                }
                else if (part is MSBE.Part.Asset)
                {
                    // Use visible geometry only as a broad-phase test. A hidden or still loading
                    // stair can have valid collision even when its model has no bounds yet.
                    var bounds = entity.GetBounds();
                    if (bounds.Max != bounds.Min)
                    {
                        if (!ray.Intersects(bounds)) continue;
                    }
                    else
                    {
                        var delta = entity.GetWorldMatrix().Translation - ray.Origin;
                        var along = MathF.Max(0, Vector3.Dot(delta, ray.Direction));
                        if ((delta - along * ray.Direction).LengthSquared() > 32f * 32f) continue;
                    }
                }
                else continue;
                if (!meshes.TryGetValue(part.ModelName, out var mesh))
                    meshes[part.ModelName] = mesh = ReadTriangles(part);
                if (mesh?.Count > 0)
                    yield return new Mesh(part, entity.GetWorldMatrix(), mesh);
            }
        }

        return Resolve(mapWorld, worldSpace ? position : Vector3.Transform(position, mapWorld),
            cursor, Candidates, solids, keepPosition);
    }
}
