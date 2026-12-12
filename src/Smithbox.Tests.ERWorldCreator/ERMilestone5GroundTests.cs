using SoulsFormats;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using System.Numerics;
using Veldrid.Utilities;
using Xunit;
using Mesh = StudioCore.Editors.MapEditor.ERWorldCreator.EREnemyGround.Mesh;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone5GroundTests
{
    private static Mesh Floor(string name, float y, byte filter = 8) =>
        new(new MSBE.Part.Collision { Name = name, HitFilterID = filter }, Matrix4x4.Identity,
            [new(-4, y, -4), new(0, y, 4), new(4, y, -4)]);

    private static Mesh Bridge(string slot4, string slot5)
    {
        var asset = new MSBE.Part.Asset { Name = "AEG100_001_0000" };
        asset.PartNames[4] = slot4;
        asset.PartNames[5] = slot5;
        return new Mesh(asset, Matrix4x4.CreateTranslation(0, 6, 0),
            [new(-2, 0, -2), new(0, 0, 2), new(2, 0, -2)]);
    }

    [Fact]
    public void SavedPlacement_RequiresTheRightModelCollisionAndUniqueGameplayIds()
    {
        const string id = "m18_00_00_00";
        var msb = ERMapScaffolder.BuildMinimalMsbe(id, Vector3.Zero, false, Vector3.Zero, out _);
        foreach (string model in new[] { "h001000", "h001400" })
        {
            msb.Models.Collisions.Add(new MSBE.Model.Collision { Name = model });
            msb.Parts.Collisions.Add(ERHavokCollisionBuilder.BuildErCollisionPart(
                model, model, id, Vector3.Zero, Vector3.Zero));
        }
        var enemy = EREnemyImporterService.BuildEnemyPart(msb, id, new EREnemyPlacementRequest
        {
            ChrId = "c8503", NpcParamId = 85030000, ThinkParamId = 85030076,
            PreferredCollisionPartName = "h001400", Position = new(1, 3, 4)
        }, out var entityId);
        var saved = MSBE.Read(msb.Write(ERWorldCreatorConstants.ErDcxType));
        EREnemyGround.VerifyPlacement(saved, enemy);
        var placed = saved.Parts.Enemies.Single(p => p.ModelName == "c8503");
        placed.CollisionPartName = "h001000";
        Assert.Throws<InvalidDataException>(() => EREnemyGround.VerifyPlacement(saved, enemy));
        placed.CollisionPartName = enemy.CollisionPartName;
        placed.ThinkParamID = -1;
        Assert.Throws<InvalidDataException>(() => EREnemyGround.VerifyPlacement(saved, enemy));
        placed.ThinkParamID = enemy.ThinkParamID;
        saved.Parts.Collisions.First().EntityID = entityId;
        Assert.Throws<InvalidDataException>(() => EREnemyGround.VerifyPlacement(saved, enemy));
    }

    [Fact]
    public void SharedMapOrigins_UseTheFloorUnderTheEnemyInsteadOfTheFirstCollision()
    {
        // Like m18, the parts share a zero origin. The floor heights are in the mesh vertices.
        var below = Floor("h000100", -8);
        var ground = Floor("h000200", 3);
        var above = Floor("h000300", 9);
        var result = EREnemyGround.Resolve(Matrix4x4.Identity, new Vector3(1, 4, 0), null,
            _ => [below, ground, above], ["h000100", "h000200", "h000300"]);

        Assert.Equal("h000200", result.Collision);
        Assert.Equal("h000200", result.Surface);
        Assert.Equal(3.05f, result.Position.Y, 3);
    }

    [Theory]
    [InlineData(false, 6.05f)]
    [InlineData(true, 6.75f)]
    public void RaisedAsset_PrefersSlotFiveEvenWhenSlotFourIsTheUnderlyingMapFloor(bool keepPosition, float y)
    {
        var floor = Floor("h000100", 0);
        var bridge = Bridge("h000100", "h000200");
        var result = EREnemyGround.Resolve(Matrix4x4.Identity, new Vector3(0, 6.75f, 0), null,
            _ => [floor, bridge], ["h000100", "h000200"], keepPosition);

        Assert.Equal(bridge.Part.Name, result.Surface);
        Assert.Equal("h000200", result.Collision);
        Assert.Equal(y, result.Position.Y, 3);
    }

    [Theory]
    [InlineData("h000200", null, "h000200")]
    [InlineData("h000200", "hInvalid", "h000200")]
    [InlineData("hInvalid", "hMissing", "h000100")]
    public void Asset_UsesSolidSlotFourThenTheMapTriangle(string slot4, string slot5, string expected)
    {
        var floor = Floor("h000100", 0);
        var bridge = Bridge(slot4, slot5);
        var result = EREnemyGround.Resolve(Matrix4x4.Identity, new Vector3(0, 7, 0), null,
            _ => [bridge, floor], ["h000100", "h000200"]);

        Assert.Equal(expected, result.Collision);
        Assert.Equal(bridge.Part.Name, result.Surface);
        Assert.Equal(6.05f, result.Position.Y, 3);
    }

    [Fact]
    public void UnlinkedAssetWithoutMapCollision_CannotLoadTheEnemy()
    {
        var bridge = Bridge(null, "hMissing");
        Assert.Throws<InvalidOperationException>(() => EREnemyGround.Resolve(Matrix4x4.Identity,
            new Vector3(0, 7, 0), null, _ => [bridge], []));
    }

    [Fact]
    public void RotatedTranslatedMap_ReturnsTheSnappedPointInMapCoordinates()
    {
        var map = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(240, 30, -80);
        var tile = Floor("h000100", 2) with { World = Matrix4x4.CreateTranslation(12, 0, 5) * map };
        var world = Vector3.Transform(new Vector3(13, 4, 4), map);
        var result = EREnemyGround.Resolve(map, world, null, _ => [tile], ["h000100"]);

        Assert.Equal(13f, result.Position.X, 3);
        Assert.Equal(2.05f, result.Position.Y, 3);
        Assert.Equal(4f, result.Position.Z, 3);
    }

    [Fact]
    public void SteepTriangle_IsNotWalkable()
    {
        var ramp = Floor("h000100", 0) with
        {
            Triangles = [new(-4, -16, -4), new(0, 0, 4), new(4, 16, -4)]
        };
        Assert.Throws<InvalidOperationException>(() => EREnemyGround.Resolve(Matrix4x4.Identity,
            Vector3.UnitY, null, _ => [ramp], ["h000100"]));
    }

    [Fact]
    public void NoTriangleAtPoint_DoesNotInventAGroundPlane()
    {
        var floor = Floor("h000100", 0);
        Assert.Throws<InvalidOperationException>(() => EREnemyGround.Resolve(Matrix4x4.Identity,
            new Vector3(20, 1, 20), null, _ => [floor], ["h000100"]));
    }

    [Fact]
    public void Killplane_IsNeverAStandingSurface()
    {
        var deathPlane = Floor("h000100", 0, filter: 15);
        Assert.Throws<InvalidOperationException>(() => EREnemyGround.Resolve(Matrix4x4.Identity,
            Vector3.UnitY, null, _ => [deathPlane], []));
    }

    [Fact]
    public void CursorPick_UsesTheRayHitInsteadOfTheSuggestedPosition()
    {
        var floor = Floor("h000100", 0);
        var cursor = new Ray(new Vector3(-2, 4, 0), Vector3.Normalize(new Vector3(3, -4, 0)));
        var result = EREnemyGround.Resolve(Matrix4x4.Identity, new Vector3(50, 5, 50), cursor,
            _ => [floor], ["h000100"]);

        Assert.Equal(1f, result.Position.X, 3);
        Assert.Equal(0.05f, result.Position.Y, 3);
        Assert.Equal(0f, result.Position.Z, 3);
        Assert.Equal("h000100", result.Collision);
    }
}
