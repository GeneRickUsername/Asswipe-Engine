using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Furniture;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.ServerTests;

/// <summary>A player who sits in a buggy goes through a wormhole with it, and is told what is on the other side.</summary>
[Collection(OnlineCollection.Name)]
public sealed class WormholeRideOnlineTests(OnlineServer online)
{
    private List<Entity> All<T>()
    {
        var found = new List<Entity>();
        online.Core.World.Query(new QueryDescription().WithAll<T>(), (Entity e) => found.Add(e));
        return found;
    }

    [Fact]
    public void ABuggyRollsThroughAWormholeWithItsDriver()
    {
        // A floor of its own, over everything else.
        var (left, home) = (online.Player.Get<TransformComponent>().Position, new Vector3D<double>(0, 100, 0));
        online.Player.Get<TransformComponent>().Position = home;
        var floor = online.Spawn("MapBrush", new Vector3(0f, -0.25f, 0f));
        floor.Get<MapBrushComponent>().Size = new Vector3(120f, 0.5f, 60f);
        var made = new List<Entity>
        {
            floor,
            online.Core.World.Create(new TransformComponent { Position = home, Rotation = Quaternion.Identity, Scale = Vector3.One }, new GravityBoxComponent { Size = new Vector3(200f, 30f, 60f), Strength = 1f })
        };
        try
        {
            var buggy = online.Spawn("Buggy", new Vector3(-12f, 0.1f, 0f));
            made.Add(buggy);
            var chair = Entity.Null;
            Assert.True(online.Until(() => !buggy.Has<AssemblyComponent>() && (chair = All<ChairComponent>().Find(c => (c.Get<TransformComponent>().Position - buggy.Get<TransformComponent>().Position).Length < 4.0)) != Entity.Null), "no seat");
            online.Player.Get<TransformComponent>().Position = chair.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 0.5);
            Assert.Null(online.System<ChairSystem>().Sit(online.Player, chair, 2f));
            Assert.True(online.Until(() => All<CarComponent>().Count == 1), "it is no car");
            var car = All<CarComponent>()[0];
            online.Run(30);

            // One mouth right ahead of it, the other far down the floor.
            var ships = online.System<ShipSystem>();
            ShipComponent Ship() => car.Get<ShipComponent>();
            var middle = online.System<SpaceSystem>().Map.Middle(0) + Ship().Position;
            Vector3 ahead = Vector3.Transform(car.Get<CarComponent>().Forward.Normal(), Ship().Motion.Rotation.ToFloat()) with { Y = 0f };
            ahead = Vector3.Normalize(ahead);
            Vector3 At(Vector3D<double> p) => (p - online.Player.Get<TransformComponent>().Position).ToFloat();
            var near = (middle + (ahead * 7f).ToDouble()) with { Y = home.Y };
            var far = home + new Vector3D<double>(30, 0, 0);
            made.Add(online.Spawn("WormholeMouth", At(near)));
            made.Add(online.Spawn("WormholeMouth", At(far)));
            var holes = online.System<WormholeSystem>();
            Assert.True(online.Until(() => holes.Open.Count == 2), $"{holes.Open.Count} mouths at {near} and {far}, the car at {middle} looks {ahead}");
            var hole = holes.Open.MinBy(h => (h.Near.Center - near).Length);
            online.Run(5);
            // From the seat, the player is told what is in the throat.
            var lamps = All<LightComponent>().Where(l => WormholeThroat.Holds(hole, l.Get<TransformComponent>().Position)).ToList();
            Assert.True(lamps.Any(l => online.Seen<LightComponent>(online.IdOf(l)) != null), string.Join("; ", lamps.Select(l => $"lamp {online.IdOf(l)}, player at {online.Player.Get<TransformComponent>().Position}")));

            // The mouth is found from the car's own space, as far off as it is.
            Vector3D<double> Eyes() => online.Player.Get<TransformComponent>().Position;
            Assert.InRange((holes.From(Eyes(), hole)!.Value.Near.Center - Eyes()).Length, 4.0, 10.0);

            bool throat = false, seen = false, tipped = false, around = false;
            double rose = 0.0;
            for (int i = 0; i < 600; i++)
            {
                // Someone pushes it: this is about the wormhole, not the engine.
                var (now, was) = (Ship().Motion, Ship().Around);
                var forward = Vector3D.Transform(car.Get<CarComponent>().Forward.Normal().ToDouble(), now.Rotation);
                ships.Keep(car, now with { Velocity = new(forward.X * 3.0, now.Velocity.Y, forward.Z * 3.0) });
                online.Run(1);
                bool inside = online.System<SpaceSystem>().EntityOf(Ship().Around) is var space && space != Entity.Null && space.Has<WormholeThroatComponent>();
                throat |= inside;
                around |= inside && holes.ThroatAround(Eyes(), out _) != null;
                seen |= inside && online.Seen<ShipComponent>(online.IdOf(car))?.Around == Ship().Around;
                tipped |= Vector3.Transform(Vector3.UnitY, Ship().Motion.Rotation.ToFloat()).Y < 0.95f;
                if (Ship().Around == was) rose = Math.Max(rose, Math.Abs(Ship().Position.Y - now.Position.Y));
                if (throat && !inside && (Ship().Position - far).Length is > 6.0 and < 12.0) break;
            }
            string how = $"in space {Ship().Around}, {Ship().Motion}, far mouth at {far}";
            Assert.True(throat, "it never got in: " + how);
            Assert.True(around, "from the seat there is no throat around it");
            Assert.True(seen, "the player wasn't told");
            Assert.Equal(0, Ship().Around);
            Assert.InRange((Ship().Position - far).Length, 6.0, 12.0);
            Assert.False(tipped, "it tipped over: " + how);
            Assert.True(rose < 0.2, $"it jumped {rose} m up or down");
            Assert.Equal(chair, online.Player.Get<SeatedComponent>().Chair);
            Assert.Equal(car.Get<SpaceComponent>().Slot, online.System<SpaceSystem>().SlotOf(online.Player));
        }
        finally
        {
            online.System<ChairSystem>().GetUp(online.Player);
            online.Run(2);
            online.Until(() => All<CarComponent>().Count == 0);
            foreach (var e in made) if (e.IsAlive()) online.Core.World.Destroy(e);
            online.Player.Get<TransformComponent>().Position = left;
            online.Run(2);
        }
    }
}
