using System.Numerics;
using Arch.Core;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Data.Sight;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Finding what is near gives the same answers as checking everything, with far fewer checks.</summary>
public sealed class SightTests
{
    [Fact]
    public void TheGridFindsWhatCheckingEverythingFinds()
    {
        var random = new Random(7);
        double Far() => (random.NextDouble() - 0.5) * 20000;
        var things = Enumerable.Range(0, 10000).Select(i => (Id: i, Level: i < 9000 ? SightLevel.Small : i < 9990 ? SightLevel.Large : SightLevel.Everywhere, At: new Vector3D<double>(Far(), Far() * 0.05, Far()))).ToList();
        var grid = new SightGrid<int>((64f, 300f), (512f, 5000f));
        for (int tick = 0; tick < 2; tick++)
        {
            grid.Clear();
            foreach (var (id, level, at) in things) grid.Add(level, at, id);
            foreach (var eye in things.Take(64).Select(t => t.At))
            {
                var seen = new List<int>();
                grid.Around(eye, seen.Add);
                var expected = things.Where(t => t.Level == SightLevel.Everywhere || (t.At - eye).Length <= (t.Level == SightLevel.Small ? 300.0 : 5000.0)).Select(t => t.Id);
                Assert.Equal(expected.Order(), seen.Order());
            }
            Assert.InRange(grid.Checked, 1, 64 * things.Count / 10);
        }
    }

    [Fact]
    public void PlayersOnBothSidesOfAPlanetHitTheirOwnWallsExactly()
    {
        using var world = World.Create();
        // On the ground, high over it, and on the other side of a planet as big as Earth.
        Vector3D<double>[] places = [new(0.1, 0.2, 0.3), new(6371000.1, 12.34, -7.7), new(6371000.1, 90012.34, -7.7), new(-6371000.3, 0.1, 42.6)];
        foreach (var at in places)
            for (int i = 0; i < 20; i++)
                world.Create(new MapBrushComponent { Collide = true, Size = Vector3.One }, new TransformComponent { Position = at + new Vector3D<double>(5 + i * 20, 0, 0) });
        var query = new MapCollisionQuery(world, null!) { Remembers = true };
        foreach (var at in places)
        {
            // Two points a tenth of a millimetre apart don't hit at the same distance.
            Assert.True(query.RaycastWorld(at, Vector3.UnitX, 100f, out var hit));
            Assert.Equal(4.5f, hit.Distance, 5e-5f);
            Assert.True(query.RaycastWorld(at + new Vector3D<double>(1e-4, 0, 0), Vector3.UnitX, 100f, out hit));
            Assert.Equal(4.4999f, hit.Distance, 5e-5f);
            Assert.False(query.RaycastWorld(at, -Vector3.UnitX, 100f, out _));
        }
    }

    [Fact]
    public void ARayThroughTheTreeHitsWhatItHitsWithoutIt()
    {
        using var world = World.Create();
        var random = new Random(3);
        Vector3 Any(float size) => new((random.NextSingle() - 0.5f) * size, (random.NextSingle() - 0.5f) * size, (random.NextSingle() - 0.5f) * size);
        for (int i = 0; i < 500; i++)
            world.Create(new MapBrushComponent { Collide = i % 10 != 0, Size = Vector3.Abs(Any(12f)) + new Vector3(0.2f) },
                new TransformComponent { Position = new Vector3D<double>(Any(100f).X, Any(100f).Y, Any(100f).Z), Rotation = Quaternion.Normalize(new Quaternion(Any(2f), 1f)), Scale = Vector3.One });
        var slow = new MapCollisionQuery(world, null!);
        var fast = new MapCollisionQuery(world, null!) { Remembers = true };
        int hits = 0;
        for (int i = 0; i < 400; i++)
        {
            Vector3 from = Any(110f), dir = i % 4 == 0 ? Vector3.UnitX : Any(2f);
            bool expected = slow.RaycastWorld(from, dir, 150f, out var a), got = fast.RaycastWorld(from, dir, 150f, out var b);
            Assert.Equal(expected, got);
            if (!expected) continue;
            hits++;
            Assert.Equal(a.Distance, b.Distance, 1e-4f);
        }
        Assert.InRange(hits, 50, 399);

        // Something new is only seen after time has passed.
        world.Create(new MapBrushComponent { Collide = true, Size = Vector3.One }, new TransformComponent { Position = new Vector3D<double>(1000, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One });
        Assert.False(fast.RaycastWorld(new Vector3(990, 0, 0), Vector3.UnitX, 20f, out _));
        fast.Look();
        Assert.True(fast.RaycastWorld(new Vector3(990, 0, 0), Vector3.UnitX, 20f, out _));
    }
}
