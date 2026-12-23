using System.Numerics;
using Asswipe.Client.Audio.Acoustics;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Fights and sounds are the same on the far side of an Earth as at the middle of the world, where a float steps by half a metre.</summary>
public sealed class FarPlacesTests
{
    private static readonly Vector3D<double> Far = new(6371000.3, 12.1, -6371000.7);

    [Fact]
    public void ARailStopsWhatCrossesItAnywhere()
    {
        DefenseOutcome Struck(Vector3D<double> place, double side)
        {
            var state = new DefenderState
            {
                Blocking = true, BlockTime = 10f, HasHitPoint = true, HitPoint = place, RigOrigin = place, RigRotation = Quaternion.Identity,
                Guard = new CombatWeaponPrototype { ID = "Guard", Kind = WeaponKind.Blade, GuardStrength = 1000f },
                Rails = [new BlockRailWorld { Name = "blade", A = place + new Vector3D<double>(side, -0.5, -0.3), B = place + new Vector3D<double>(side, 0.5, -0.3), Radius = 0.02f }],
            };
            return DefenseRules.Resolve(state, new DamageInput { IsMelee = true, Type = DamageType.Blade, Direction = Vector3.UnitZ }, HitZone.Chest);
        }

        foreach (var place in new[] { default, Far })
        {
            Assert.Equal(DefenseOutcome.Blocked, Struck(place, 0.05));
            Assert.Equal(DefenseOutcome.None, Struck(place, 0.12));
        }
    }

    [Fact]
    public void ASoundTakesTheSameWayAnywhere()
    {
        SoundRoute Route(Vector3D<double> place)
        {
            var hole = new Wormhole(new WormholeEnd(place + new Vector3D<double>(10, 0, 0), Quaternion.Identity), new WormholeEnd(place + new Vector3D<double>(1000, 0, 0), Quaternion.Identity), 3.0);
            return SoundRoute.Find([hole, hole.Back], place, place + new Vector3D<double>(1000, 0, 8), 1f, place);
        }

        SoundRoute near = Route(default), far = Route(Far);
        Assert.NotNull(far.Hole);
        Assert.Equal(near.Distance, far.Distance, 0.001f);
        Assert.True(Vector3.Distance(near.From, far.From) < 0.001f && Vector3.Distance(near.Exit, far.Exit) < 0.001f);
    }
}
