using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Network;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Ghosts see ghosts; the living only see what ghost hands hold.</summary>
public sealed class GhostSightTests : IDisposable
{
    private readonly World _world = World.Create();
    public void Dispose() => World.Destroy(_world);

    private Entity In(PlacementKind kind, Entity holder) => _world.Create(new ItemPlacementComponent { Kind = kind, Holder = holder });

    [Fact]
    public void OnlyGhostsSeeAGhost()
    {
        Entity ghost = _world.Create(new GhostBodyComponent()), other = _world.Create(new GhostBodyComponent());
        Assert.True(GhostSight.Visible(ghost, other, seesGhosts: true));
        Assert.False(GhostSight.Visible(ghost, Entity.Null, seesGhosts: false));
        Assert.False(GhostSight.Visible(ghost, ghost, seesGhosts: true)); // its player has a local one
        Assert.True(GhostSight.Visible(_world.Create(), Entity.Null, seesGhosts: false));
    }

    [Fact]
    public void EveryoneSeesWhatItHoldsAndNobodyWhatItStores()
    {
        var ghost = _world.Create(new GhostBodyComponent { Admin = true });
        var bag = In(PlacementKind.Worn, ghost);
        var held = In(PlacementKind.Hand, ghost);
        Entity stored = In(PlacementKind.Grid, bag), inHeld = In(PlacementKind.Grid, held);

        Assert.True(GhostSight.Visible(held, Entity.Null, seesGhosts: false));
        foreach (var sees in new[] { false, true })
        {
            Assert.False(GhostSight.Visible(bag, Entity.Null, sees));
            Assert.False(GhostSight.Visible(stored, Entity.Null, sees));
            Assert.False(GhostSight.Visible(inHeld, Entity.Null, sees));
        }
        Assert.True(GhostSight.Visible(stored, ghost, seesGhosts: true));
        Assert.True(GhostSight.Visible(In(PlacementKind.Hand, _world.Create()), Entity.Null, seesGhosts: false));
    }

    [Fact]
    public void HandsFloatBesideTheView()
    {
        var eyes = new TransformComponent { Position = new Vector3D<double>(5, 2, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) };
        var right = GhostBodyComponent.HandAt(eyes, 0);
        var left = GhostBodyComponent.HandAt(eyes, 1);
        Assert.True(right.X < 5 && left.X > 5); // turned around, so right is -X
        Assert.Equal(0.6, right.Z, 3);
        Assert.Equal(right.Y, left.Y, 6);
    }
}
