using Havok;
using Havok.Files;
using Havok.hk2018;
using Havok.Shared;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Editors.MapEditor;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class DuplicateToMapTests
{
    private static MapContainer CreateFakeMapContainer(string name)
    {
        var map = (MapContainer)RuntimeHelpers.GetUninitializedObject(typeof(MapContainer));
        map.Name = name;
        map.Objects = new List<Entity>();
        map.LoadState = MapContentLoadState.Loaded;
        return map;
    }

    [Fact]
    public void MsbEntity_MapID_UpdatesWhenContainingMapOrContainerChanges()
    {
        var sourceMap = CreateFakeMapContainer("m10_00_00_00");
        var targetMap = CreateFakeMapContainer("m60_42_36_00");

        var asset = new MSBE.Part.Asset
        {
            Name = "AEG099_001_0000",
            ModelName = "AEG099_001"
        };

        var entity = new MsbEntity(null, sourceMap, asset, MsbEntityType.Part);
        Assert.Equal("m10_00_00_00", entity.MapID);

        entity.ContainingMap = targetMap;
        Assert.Equal("m60_42_36_00", entity.MapID);
        Assert.Same(targetMap, entity.ContainingMap);

        entity.ContainingMap = sourceMap;
        Assert.Equal("m10_00_00_00", entity.MapID);

        entity.Container = targetMap;
        Assert.Equal("m60_42_36_00", entity.MapID);
    }

    [Fact]
    public void CollectReferencedCollisions_FindsAndDeduplicatesAcrossGameFormats()
    {
        // ER: Asset referencing collisions via PartNames[4]/[5] and UnkT54PartName, plus Enemy referencing via CollisionPartName
        var erSource = CreateFakeMapContainer("m10_00_00_00");
        var erColA = new MsbEntity(null, erSource, new MSBE.Part.Collision { Name = "h001000_0000", ModelName = "h001000" }, MsbEntityType.Part);
        var erColB = new MsbEntity(null, erSource, new MSBE.Part.Collision { Name = "h002000_0000", ModelName = "h002000" }, MsbEntityType.Part);
        var erColAlreadySelected = new MsbEntity(null, erSource, new MSBE.Part.Collision { Name = "h003000_0000", ModelName = "h003000" }, MsbEntityType.Part);

        var erAsset1 = new MSBE.Part.Asset { Name = "AEG099_001_0000", ModelName = "AEG099_001" };
        erAsset1.PartNames[4] = "h001000_0000";
        erAsset1.PartNames[5] = "h002000_0000";
        erAsset1.UnkT54PartName = "h003000_0000";
        var erAsset1Ent = new MsbEntity(null, erSource, erAsset1, MsbEntityType.Part);

        var erAsset2 = new MSBE.Part.Asset { Name = "AEG099_001_0001", ModelName = "AEG099_001" };
        erAsset2.PartNames[4] = "h001000_0000"; // duplicate ref to same collision
        var erAsset2Ent = new MsbEntity(null, erSource, erAsset2, MsbEntityType.Part);

        var erEnemy = new MsbEntity(null, erSource, new MSBE.Part.Enemy
        {
            Name = "c1000_0000",
            ModelName = "c1000",
            CollisionPartName = "h002000_0000"
        }, MsbEntityType.Part);

        erSource.Objects.AddRange([erColA, erColB, erColAlreadySelected, erAsset1Ent, erAsset2Ent, erEnemy]);

        var alreadySelected = new HashSet<MsbEntity> { erAsset1Ent, erAsset2Ent, erEnemy, erColAlreadySelected };
        var erCollected = DuplicateToMapCollisionHelper.CollectReferencedCollisions(
            erSource,
            [erAsset1Ent, erAsset2Ent, erEnemy],
            alreadySelected);

        Assert.Equal(2, erCollected.Count);
        Assert.Contains(erColA, erCollected);
        Assert.Contains(erColB, erCollected);
        Assert.DoesNotContain(erColAlreadySelected, erCollected);

        // DS3: Object referencing CollisionName, and transitive Collision -> UnkHitName -> Collision
        var ds3Source = CreateFakeMapContainer("m30_00_00_00");
        var ds3Col1 = new MsbEntity(null, ds3Source, new MSB3.Part.Collision
        {
            Name = "h000100_0000",
            ModelName = "h000100",
            UnkHitName = "h000200_0000"
        }, MsbEntityType.Part);
        var ds3Col2 = new MsbEntity(null, ds3Source, new MSB3.Part.Collision
        {
            Name = "h000200_0000",
            ModelName = "h000200",
            UnkHitName = "h000100_0000" // cycle check
        }, MsbEntityType.Part);
        var ds3Obj = new MsbEntity(null, ds3Source, new MSB3.Part.Object
        {
            Name = "o300100_0000",
            ModelName = "o300100",
            CollisionName = "h000100_0000"
        }, MsbEntityType.Part);

        ds3Source.Objects.AddRange([ds3Col1, ds3Col2, ds3Obj]);

        var ds3Collected = DuplicateToMapCollisionHelper.CollectReferencedCollisions(
            ds3Source,
            [ds3Obj],
            new HashSet<MsbEntity> { ds3Obj });

        Assert.Equal(2, ds3Collected.Count);
        Assert.Contains(ds3Col1, ds3Collected);
        Assert.Contains(ds3Col2, ds3Collected);
    }

    [Fact]
    public void RewriteCollisionReferences_UpdatesClonesWithoutMutatingSources()
    {
        var sourceMap = CreateFakeMapContainer("m10_00_00_00");
        var targetMap = CreateFakeMapContainer("m11_00_00_00");

        var srcAsset = new MSBE.Part.Asset { Name = "AEG099_001_0000", ModelName = "AEG099_001" };
        srcAsset.PartNames[4] = "h001000_0000";
        srcAsset.UnkT54PartName = "h001000_0000";
        var srcAssetEnt = new MsbEntity(null, sourceMap, srcAsset, MsbEntityType.Part);

        var srcEnemyEnt = new MsbEntity(null, sourceMap, new MSBE.Part.Enemy
        {
            Name = "c1000_0000",
            ModelName = "c1000",
            CollisionPartName = "h001000_0000"
        }, MsbEntityType.Part);

        var cloneAssetEnt = (MsbEntity)srcAssetEnt.Clone();
        cloneAssetEnt.ContainingMap = targetMap;
        var cloneEnemyEnt = (MsbEntity)srcEnemyEnt.Clone();
        cloneEnemyEnt.ContainingMap = targetMap;

        var newColEnt = new MsbEntity(null, targetMap, new MSBE.Part.Collision
        {
            Name = "h001001_0000",
            ModelName = "h001001"
        }, MsbEntityType.Part);

        targetMap.Objects.AddRange([cloneAssetEnt, cloneEnemyEnt, newColEnt]);

        var nameMap = new Dictionary<(string SourceMapId, string SourceName), string>
        {
            [("m10_00_00_00", "h001000_0000")] = "h001001_0000"
        };

        DuplicateToMapCollisionHelper.RewriteCollisionReferences(
            [(srcAssetEnt, cloneAssetEnt), (srcEnemyEnt, cloneEnemyEnt)],
            nameMap);

        // Sources stay untouched
        Assert.Equal("h001000_0000", ((MSBE.Part.Asset)srcAssetEnt.WrappedObject).PartNames[4]);
        Assert.Equal("h001000_0000", ((MSBE.Part.Asset)srcAssetEnt.WrappedObject).UnkT54PartName);
        Assert.Equal("h001000_0000", ((MSBE.Part.Enemy)srcEnemyEnt.WrappedObject).CollisionPartName);

        // Clones point to the new collision in targetMap
        Assert.Equal("h001001_0000", ((MSBE.Part.Asset)cloneAssetEnt.WrappedObject).PartNames[4]);
        Assert.Equal("h001001_0000", ((MSBE.Part.Asset)cloneAssetEnt.WrappedObject).UnkT54PartName);
        Assert.Equal("h001001_0000", ((MSBE.Part.Enemy)cloneEnemyEnt.WrappedObject).CollisionPartName);

        // Reference maps and MapCheck resolve cleanly with zero BrokenReference issues
        Entity.BuildReferenceMaps(targetMap.Objects);
        Assert.True(cloneAssetEnt.References.ContainsKey("h001001_0000"));
        Assert.True(cloneEnemyEnt.References.ContainsKey("h001001_0000"));
        Assert.Contains(cloneAssetEnt, newColEnt.GetReferencingObjects());
        Assert.Contains(cloneEnemyEnt, newColEnt.GetReferencingObjects());

        var project = (ProjectEntry)RuntimeHelpers.GetUninitializedObject(typeof(ProjectEntry));
        project.Descriptor = new ProjectDescriptor { ProjectType = ProjectType.ER };
        project.Handler = (ProjectEditorHandler)RuntimeHelpers.GetUninitializedObject(typeof(ProjectEditorHandler));

        var issues = MapCheck.Run(project, [targetMap]);
        Assert.DoesNotContain(issues, i => i.Kind == MapCheckKind.BrokenReference);
    }

    [Fact]
    public void HavokCollisionBank_RenameBodiesAndRebindTagfile_RoundTripsCleanly()
    {
        var vertices = new Vector3[]
        {
            new(0, 0, 0),
            new(4, 0, 0),
            new(0, 0, 4),
            new(4, 0, 4)
        };
        var indices = new int[] { 0, 1, 2, 1, 3, 2 };
        var materials = new uint[] { 1, 1 };

        var doc = ERHavokCollisionBuilder.BuildStandaloneErDocument(
            vertices,
            indices,
            materials,
            "h001000");

        HavokCollisionBank.RenameCollisionDocumentBodies(doc, "001000", "001234", "h001234");
        var rebound = HavokCollisionBank.RebindTagfileDocument(doc, null);

        var bodies = CollisionGeometry.Bodies(rebound.Objects).ToList();
        Assert.Single(bodies);
        var body = Assert.IsAssignableFrom<hknpBodyCinfo>(bodies[0]);
        Assert.Equal("h001234", body.m_name);

        var submeshes = CollisionGeometry.Submeshes(rebound.Objects);
        Assert.Single(submeshes);
        Assert.True(submeshes[0].Count >= 6);

        // Also verify round-trip serialization succeeds cleanly
        var bytes = HavokFile.Write(rebound);
        var reread = HavokFile.Read(bytes, HavokProfile.ER);
        var rereadBodies = CollisionGeometry.Bodies(reread.Objects).ToList();
        Assert.Single(rereadBodies);
        Assert.Equal("h001234", Assert.IsAssignableFrom<hknpBodyCinfo>(rereadBodies[0]).m_name);
    }
}
