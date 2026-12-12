
using Microsoft.Extensions.Logging;
using SoulsFormats;
using SoulsFormats.KF4;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Logger;
using StudioCore.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using static StudioCore.Editors.MapEditor.DuplicateAction;

namespace StudioCore.Editors.MapEditor;

public class EntDuplicateAction : ViewportAction, IMapHistoryItem
{
    public string Describe()
    {
        var objects = MapHistory.NameObjects(Clonables);

        return DuplicateToMap && TargetMap != null
            ? LOC.Get("MAP_History_Duplicate_To_Map", objects, TargetMap.Name)
            : LOC.Get("MAP_History_Duplicate", objects);
    }

    private MapEditorView View;
    private Action<bool> PostExecutionAction;

    private readonly List<MsbEntity> Clonables = new();
    private readonly List<ObjectContainer> CloneMaps = new();
    private readonly List<MsbEntity> Clones = new();
    private readonly List<MsbEntity> AllSources = new();
    private readonly List<MsbEntity> PrimaryClones = new();

    private readonly Entity TargetBTL;
    private readonly MapContainer TargetMap;

    private string CreatedMapGroupGUID = "";

    private LightAtlasEdit AtlasEdit;

    private readonly bool DuplicateToMap;
    private readonly bool CreateMapGroupEntry;
    private readonly bool IncrementEntityID;
    private readonly bool IncrementInstanceID;
    private readonly bool IncrementPartNames;
    private readonly bool ClearEntityID;
    private readonly bool ClearEntityGroupID;
    private readonly bool RandomiseRotation;
    private readonly RandomiseRotationDirection RandomRotationDir;
    private readonly float RandomRotationRange;
    private readonly bool PlaceAtListEnd;
    private readonly bool BringReferencedCollisions;
    private readonly bool PortMapPieceModels;

    /// <summary>
    /// The clones made by the first execute
    /// </summary>
    public IReadOnlyList<MsbEntity> CreatedClones => Clones;

    /// <summary>
    /// Each clone made by the first execute, with the object it was cloned from
    /// </summary>
    public IEnumerable<(MsbEntity Source, MsbEntity Clone)> CreatedPairs =>
        AllSources.Zip(Clones, (s, c) => (s, c));

    public EntDuplicateAction(MapEditorView view, 
        List<MsbEntity> objects, 
        MapContainer targetMap = null, 
        Entity targetBTL = null, 
        bool duplicateToMap = false, 
        bool createMapGroupEntry = false,
        bool incrementEntityID = false,
        bool incrementInstanceID = false,
        bool incrementPartNames = false,
        bool clearEntityID = false,
        bool clearEntityGroupID = false,
        bool randomiseRotation = false,
        RandomiseRotationDirection randomRotationDir = RandomiseRotationDirection.X,
        float randomRotationRange = 360,
        bool placeAtListEnd = false,
        bool bringReferencedCollisions = true,
        bool portMapPieceModels = false)
    {
        PlaceAtListEnd = placeAtListEnd;
        View = view;

        Clonables.AddRange(objects);

        TargetMap = targetMap;
        TargetBTL = targetBTL;

        DuplicateToMap = duplicateToMap;
        CreateMapGroupEntry = createMapGroupEntry;

        IncrementEntityID = incrementEntityID;
        IncrementInstanceID = incrementInstanceID;
        IncrementPartNames = incrementPartNames;
        ClearEntityID = clearEntityID;
        ClearEntityGroupID = clearEntityGroupID;
        RandomiseRotation = randomiseRotation;
        RandomRotationDir = randomRotationDir;
        RandomRotationRange = randomRotationRange;
        BringReferencedCollisions = bringReferencedCollisions;
        PortMapPieceModels = portMapPieceModels;
    }

    public override ActionEvent Execute(bool isRedo = false)
    {
        if (Clones.Count > 0)
        {
            for (var i = 0; i < Clones.Count; i++)
            {
                var map = CloneMaps[i] as MapContainer;
                if (map == null)
                    continue;

                var clone = Clones[i];
                var source = AllSources[i];

                clone.ContainingMap = map;
                map.Objects.Insert(GetInsertIndex(map, source, PlaceAtListEnd), clone);

                AttachToParent(map, source, clone);

                clone.AssignDrawable();
                clone.UpdateRenderModel();

                if (clone.RenderSceneMesh != null)
                {
                    clone.RenderSceneMesh.RenderSelectionOutline = true;
                    clone.RenderSceneMesh.SetSelectable(clone);
                    clone.RenderSceneMesh.AutoRegister = true;
                    clone.RenderSceneMesh.Register();
                }

                MapContainer.MarkEntityDirty(map, clone);
            }

            AtlasEdit?.Redo();

            foreach (var touchedMap in CloneMaps.OfType<MapContainer>().Distinct())
            {
                Entity.BuildReferenceMaps(touchedMap.Objects);
            }

            SelectClones();

            if (CreateMapGroupEntry)
            {
                var curSelection = View.ViewportSelection.GetEntitySelection();
                CreatedMapGroupGUID = View.SelectionGroupsTool.CreateMapGroupEntry(curSelection);
            }

            PostExecutionAction?.Invoke(false);

            return ActionEvent.ObjectAddedRemoved;
        }

        var workItems = new List<(MsbEntity Source, bool IsAutoCollision)>(Clonables.Count);
        foreach (var src in Clonables)
        {
            workItems.Add((src, false));
        }

        if (DuplicateToMap && TargetMap != null && BringReferencedCollisions)
        {
            var resolvedTarget = View.Selection.GetMapContainerFromMapID(TargetMap.Name);
            if (resolvedTarget != null)
            {
                var selectedSet = new HashSet<MsbEntity>(Clonables);
                foreach (var group in Clonables
                    .Select(e => (Entity: e, SourceMap: e.MapID != null ? View.Selection.GetMapContainerFromMapID(e.MapID) : null))
                    .Where(x => x.SourceMap != null && x.SourceMap != resolvedTarget)
                    .GroupBy(x => x.SourceMap))
                {
                    foreach (var col in DuplicateToMapCollisionHelper.CollectReferencedCollisions(
                        group.Key, group.Select(x => x.Entity), selectedSet))
                    {
                        selectedSet.Add(col);
                        workItems.Add((col, true));
                    }
                }
            }
        }

        var objectnames = new Dictionary<string, HashSet<string>>();
        var usedCollisionModelIds = new Dictionary<string, HashSet<string>>();
        var portedCollisionModels = new Dictionary<(string SourceAssetMap, string SourceModelId), string>();
        var reservedMapPieceStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var portedMapPieces = new Dictionary<(string SourceAssetMap, string SourceModelName), string>();
        var collisionNameMap = new Dictionary<(string SourceMapId, string SourceName), string>();
        var naming = CollisionEditorNaming.For(View.Project.Descriptor.ProjectType.ToString());

        foreach (var (source, isAutoCollision) in workItems)
        {
            if (source.MapID == null)
            {
                Smithbox.LogError(this,
                    LOC.Get("MAP_Actions_Duplicate_Failed", source.Name));
                continue;
            }

            MapContainer map = TargetMap != null
                ? View.Selection.GetMapContainerFromMapID(TargetMap.Name)
                : View.Selection.GetMapContainerFromMapID(source.MapID);

            if (map == null)
                continue;

            // Get list of names that exist so our duplicate names don't trample over them.
            // Keyed by the map the clones go into, as that is where the names must be unique.
            if (!objectnames.TryGetValue(map.Name, out var names))
            {
                names = new HashSet<string>();
                foreach (Entity n in map.Objects)
                {
                    if (!string.IsNullOrEmpty(n.Name))
                        names.Add(n.Name);
                }

                objectnames[map.Name] = names;
            }

            var sourceMap = View.Selection.GetMapContainerFromMapID(source.MapID);
            var isCrossMap = DuplicateToMap && TargetMap != null && sourceMap != null && sourceMap != map;

            var newobj = (MsbEntity)source.Clone();
            // Set target map before parenting, naming, or loading drawables so MapID and asset paths match the target map
            newobj.ContainingMap = map;

            if (isCrossMap && EntityHelper.IsPartCollision(newobj))
            {
                if (!usedCollisionModelIds.TryGetValue(map.Name, out var usedIds))
                {
                    usedIds = DuplicateToMapCollisionHelper.GetUsedCollisionModelIds(View, map);
                    usedCollisionModelIds[map.Name] = usedIds;
                }

                var sourceModelName = source.GetPartModelName();
                var targetModelName = DuplicateToMapCollisionHelper.PortCollisionModel(
                    View, sourceMap, map, source, newobj, usedIds, portedCollisionModels);

                if (!string.IsNullOrEmpty(targetModelName) &&
                    !string.Equals(targetModelName, sourceModelName, StringComparison.OrdinalIgnoreCase))
                {
                    var newColName = naming.PartName(targetModelName, names, out var colInstance);
                    names.Add(newColName);
                    newobj.Name = newColName;
                    DuplicateToMapCollisionHelper.SetIntProperty(newobj.WrappedObject, "InstanceID", colInstance);
                }
                else if (!string.IsNullOrEmpty(source.Name) && !names.Contains(source.Name))
                {
                    newobj.Name = source.Name;
                    names.Add(newobj.Name);
                }
                else
                {
                    GenerateUniqueName(source, newobj, names);
                }

                if (!string.IsNullOrEmpty(source.Name))
                {
                    collisionNameMap[(sourceMap.Name, source.Name)] = newobj.Name;
                }

                if (isAutoCollision)
                {
                    DuplicateToMapCollisionHelper.ClearAutoBroughtCollisionIds(naming, newobj);
                }
            }
            else if (isCrossMap && PortMapPieceModels && EntityHelper.IsPartMapPiece(newobj))
            {
                var sourceModelName = source.GetPartModelName();
                var targetModelName = DuplicateToMapCollisionHelper.PortMapPieceModel(
                    View.Project, sourceMap, map, source, newobj, reservedMapPieceStems, portedMapPieces);

                if (!string.IsNullOrEmpty(targetModelName) &&
                    !string.IsNullOrEmpty(sourceModelName) &&
                    !string.Equals(targetModelName, sourceModelName, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(source.Name) &&
                    source.Name.StartsWith(sourceModelName, StringComparison.OrdinalIgnoreCase))
                {
                    var baseName = targetModelName + source.Name.Substring(sourceModelName.Length);
                    newobj.Name = MsbNaming.MakeUnique(baseName, names, alwaysNew: false);
                }
                else
                {
                    GenerateUniqueName(source, newobj, names);
                }
            }
            else
            {
                GenerateUniqueName(source, newobj, names);
            }

            map.Objects.Insert(GetInsertIndex(map, source, PlaceAtListEnd), newobj);

            AttachToParent(map, source, newobj);

            newobj.AssignDrawable();
            newobj.UpdateRenderModel();

            if (newobj.RenderSceneMesh != null)
            {
                newobj.RenderSceneMesh.RenderSelectionOutline = true;
                newobj.RenderSceneMesh.SetSelectable(newobj);
            }

            // Marked on redo as well, as the clones are re-added to the map
            MapContainer.MarkEntityDirty(map, newobj);

            Clones.Add(newobj);
            CloneMaps.Add(map);
            AllSources.Add(source);

            if (!isAutoCollision)
            {
                PrimaryClones.Add(newobj);

                if (IncrementEntityID)
                {
                    MapEditorActionHelper.SetUniqueEntityID(View, newobj, map);
                }

                if (IncrementInstanceID)
                {
                    MapEditorActionHelper.SetUniqueInstanceID(View, newobj, map);
                }

                if (IncrementPartNames)
                {
                    MapEditorActionHelper.SetSelfPartNames(View, newobj, map);
                }

                if (ClearEntityID)
                {
                    MapEditorActionHelper.ClearEntityID(View, newobj, map);
                }

                if (ClearEntityGroupID)
                {
                    MapEditorActionHelper.ClearEntityGroupID(View, newobj, map);
                }

                if (RandomiseRotation)
                {
                    MapEditorActionHelper.RandomiseRotation(View, newobj, map, RandomRotationDir, RandomRotationRange);
                }
            }
        }

        DuplicateToMapCollisionHelper.RewriteCollisionReferences(CreatedPairs, collisionNameMap);

        AtlasEdit = LightAtlasEdit.ForNewParts(Clones, CloneMaps);

        foreach (var touchedMap in CloneMaps.OfType<MapContainer>().Distinct())
        {
            Entity.BuildReferenceMaps(touchedMap.Objects);
        }

        SelectClones();

        if (CreateMapGroupEntry)
        {
            var curSelection = View.ViewportSelection.GetEntitySelection();
            CreatedMapGroupGUID = View.SelectionGroupsTool.CreateMapGroupEntry(curSelection);
        }

        PostExecutionAction?.Invoke(false);

        return ActionEvent.ObjectAddedRemoved;
    }

    private void AttachToParent(MapContainer map, MsbEntity source, MsbEntity clone)
    {
        if (TargetBTL != null && clone.WrappedObject is BTL.Light)
        {
            TargetBTL.AddChild(clone);
        }
        else if (DuplicateToMap && TargetMap != null)
        {
            // Duping to a targeted map, update parent. The container resolved by ID is used, as
            // the one passed in may be from an earlier load of the map. MSB entries go under the root,
            // as at load; under the map offset node they would be drawn shifted by the map's offset.
            MapPlacement.GetDefaultParent(map, clone).AddChild(clone);
        }
        else if (source.Parent != null)
        {
            var idx = source.Parent.ChildIndex(source);
            source.Parent.AddChild(clone, idx + 1);
        }
    }

    private void SelectClones()
    {
        View.ViewportSelection.ClearSelection();
        foreach (MsbEntity c in PrimaryClones)
        {
            View.ViewportSelection.AddSelection(c);
        }
    }

    public void SetPostExecutionAction(Action<bool> action)
    {
        PostExecutionAction = action;
    }

    public override ActionEvent Undo()
    {
        AtlasEdit?.Undo();

        for (var i = 0; i < Clones.Count(); i++)
        {
            var map = CloneMaps[i] as MapContainer;

            MapContainer.MarkEntityDirty(map, Clones[i]);
            EntityPlacement.Detach(map, Clones[i]);

            if (Clones[i].RenderSceneMesh != null)
            {
                Clones[i].RenderSceneMesh.AutoRegister = false;
                Clones[i].RenderSceneMesh.UnregisterWithScene();
            }

            Clones[i].CollisionSceneMesh = null;
            Clones[i].CollisionLayerMeshes = null;
            Clones[i].PrefabMemberMeshes = null;
            Clones[i].PrefabMemberCollisionMeshes = null;
            Clones[i].SelectionFillMesh = null;
            Clones[i].SelectionWireMesh = null;
            Clones[i].ClearGrass();
            Clones[i].ClearEdgePoints();
            Clones[i].ClearWalls();
        }

        foreach (var touchedMap in CloneMaps.OfType<MapContainer>().Distinct())
        {
            Entity.BuildReferenceMaps(touchedMap.Objects);
        }

        // The clones no longer exist, so hand the selection (and its outline) back to the originals
        View.ViewportSelection.ClearSelection();
        foreach (MsbEntity c in Clonables)
        {
            View.ViewportSelection.AddSelection(c);
        }

        if (CreateMapGroupEntry)
        {
            View.SelectionGroupsTool.DeleteMapGroupEntry(CreatedMapGroupGUID);
        }

        if (PostExecutionAction != null)
        {
            PostExecutionAction.Invoke(false);
        }

        return ActionEvent.ObjectAddedRemoved;
    }

    /// <summary>
    /// Where a clone goes in the target map's object list: straight after its source if the source is in that map
    /// (unless placing at the list end), otherwise after the last object of the same type (so a pasted or
    /// duplicated-to-map object joins its type, rather than going to the front of the list, ahead of every other
    /// object), or at the end if there is none.
    /// </summary>
    private static int GetInsertIndex(MapContainer map, MsbEntity source, bool placeAtListEnd)
    {
        var sourceIndex = map.Objects.IndexOf(source);

        if (sourceIndex >= 0 && !placeAtListEnd)
            return sourceIndex + 1;

        var type = source.WrappedObject?.GetType();

        if (type != null)
        {
            for (var i = map.Objects.Count - 1; i >= 0; i--)
            {
                if (map.Objects[i].WrappedObject?.GetType() == type)
                    return i + 1;
            }
        }

        return map.Objects.Count;
    }

    private void GenerateUniqueName(MsbEntity source, MsbEntity clone, HashSet<string> names)
    {
        // A copy always gets a name of its own, even in a map where the source's name is free
        clone.Name = MsbNaming.MakeUnique(source.Name, names, alwaysNew: true);
    }
}
