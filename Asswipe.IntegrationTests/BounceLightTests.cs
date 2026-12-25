using System.Numerics;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Prototypes.Graphics;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>What decides which bounced light is traced, and when.</summary>
public sealed class BounceLightTests
{
    private static LightKey Lamp(float x, float bright = 1f) => new(new Vector4(x, 0, 0, 1), new Vector4(0, -1, 0, 10), new Vector4(1, 1, 1, bright), default);

    private static LightKey Sun(float degrees)
    {
        float a = degrees * MathF.PI / 180f;
        return new(default, new Vector4(MathF.Cos(a), -MathF.Sin(a), 0, 1000), new Vector4(1, 1, 1, 2), default);
    }

    private static List<LightChange> Look(LightChanges<string> lights, double now, params (string Id, LightKey Light)[] there)
    {
        lights.Begin();
        foreach (var (id, light) in there) lights.Look(id, 0, light, now);
        lights.End();
        return [.. lights.Changed];
    }

    [Fact]
    public void ALampTellsWhereItCameWentAndMoved()
    {
        var lights = new LightChanges<string>(1f, 1f);
        Assert.Equal([new LightChange(0, Vector3.Zero, 10f, false, false)], Look(lights, 0, ("a", Lamp(0))));
        Assert.Empty(Look(lights, 5, ("a", Lamp(0))));
        // It is told of both the place it left and the one it is at. One that goes on moving does so gradually.
        Assert.Equal([0f, 5f], Look(lights, 6, ("a", Lamp(5))).Select(c => c.At.X));
        Assert.All(Look(lights, 6.1, ("a", Lamp(6))), c => Assert.True(c.Gradual));
        Assert.All(Look(lights, 9, ("a", Lamp(6, bright: 0.5f))), c => Assert.False(c.Gradual));
        Assert.Equal([new LightChange(0, new Vector3(6, 0, 0), 10f, false, false)], Look(lights, 9.1));
        Assert.Empty(Look(lights, 9.2));
    }

    [Fact]
    public void TheSunCountsAgainAfterEveryStep()
    {
        var lights = new LightChanges<string>(0f, 1f);
        int changes = 0;
        for (int i = 0; i <= 100; i++)
            foreach (var change in Look(lights, i * 0.1, ("sun", Sun(30 + i * 0.05f)))) { changes++; Assert.True(change.Everywhere); }
        Assert.InRange(changes, 4, 6);
    }

    [Fact]
    public void ACarThatTurnsInTheSunKeepsItsLight()
    {
        // Its sun turns round it, after it stood still for long.
        var lights = new LightChanges<string>(1f, 1f);
        var cache = new ProbeCache(100, Rules);
        var key = ProbeKey.At(0, 0, Vector3.One);
        cache.See(key, pixel: true, 0);
        while (Trace(cache, 10, 0).Count > 0) { }
        Look(lights, 0, ("sun", Sun(30)));
        int changes = 0;
        for (int i = 1; i <= 90; i++)
        {
            double now = 10 + i / 60.0;
            foreach (var change in Look(lights, now, ("sun", Sun(30 + i * 1.5f))))
            {
                changes++;
                Assert.True(change.Everywhere && change.Gradual);
                cache.DisturbAll(change.Space, change.Gradual);
            }
            cache.See(key, pixel: true, now);
            // It is worked out again all the time, a little each, and always shown in full.
            var chunk = Trace(cache, 10, now).Single();
            Assert.Equal(1f, ProbeCache.Trust(chunk.Passes));
            Assert.InRange(ProbeCache.Share(chunk.Passes - 1), 0.01f, 0.25f);
        }
        Assert.Equal(90, changes);
        // A sun that jumps is another one.
        Assert.False(Look(lights, 100, ("sun", Sun(30 + 135 + 60))).Single().Gradual);
    }

    private static readonly BounceLightPrototype Rules = new();

    private static List<ProbeChunk> Trace(ProbeCache cache, int count, double now, Func<int, Vector3?>? eye = null)
    {
        var taken = new List<ProbeChunk>();
        cache.Take(count, now, eye ?? (_ => Vector3.Zero), taken);
        foreach (var chunk in taken) cache.Traced(chunk);
        return taken;
    }

    [Fact]
    public void AChunkIsMadeWhenItIsSeenAndLeftAloneOnceItIsGood()
    {
        var cache = new ProbeCache(100, Rules);
        Assert.Empty(Trace(cache, 10, 0));
        ProbeKey near = ProbeKey.At(0, 0, new Vector3(1, 1, 1)), far = ProbeKey.At(0, 0, new Vector3(50, 1, 1));
        cache.See(far, pixel: true, 0);
        cache.See(near, pixel: true, 0);
        Assert.Equal(near, Trace(cache, 1, 0).Single().Key);
        Assert.Equal(far, Trace(cache, 1, 0).Single().Key); // nothing yet comes before not finished
        int more = 0;
        while (Trace(cache, 10, 0) is { Count: > 0 } taken) more += taken.Count;
        Assert.Equal(2 * Rules.Passes - 2, more);
        // Looking at it goes on costing nothing.
        cache.See(near, pixel: true, 1);
        Assert.Empty(Trace(cache, 10, 1));
        // Looking away and back neither.
        cache.See(near, pixel: true, 1000);
        Assert.Empty(Trace(cache, 10, 1000));
    }

    [Fact]
    public void AChangeTracesOnlyWhatItReachesAndOnlyInSight()
    {
        var cache = new ProbeCache(100, Rules);
        ProbeKey near = ProbeKey.At(0, 0, new Vector3(1, 1, 1)), far = ProbeKey.At(0, 0, new Vector3(50, 1, 1)), ship = ProbeKey.At(3, 0, new Vector3(1, 1, 1));
        void SeeAll(double now) { foreach (var key in new[] { near, far, ship }) cache.See(key, pixel: true, now); }
        SeeAll(0);
        while (Trace(cache, 10, 0).Count > 0) { }

        cache.Disturb(0, new Vector3(2, 1, 1), 5f, gradual: false);
        Assert.Equal(near, Trace(cache, 10, 0).Single().Key);
        while (Trace(cache, 10, 0).Count > 0) { }
        cache.DisturbAll(3);
        Assert.Equal(ship, Trace(cache, 10, 0).Single().Key);
        // Nobody looks for a while: it waits, and is not forgotten.
        Assert.Empty(Trace(cache, 10, 100));
        Assert.Equal(2, cache.Find(ship)!.Passes);
        SeeAll(100);
        Assert.Equal(ship, Trace(cache, 10, 100).Single().Key);
        // The ship isn't in sight.
        Assert.Empty(Trace(cache, 10, 100, space => space == 3 ? null : Vector3.Zero));

        // Next to something that moves, most of what is known is kept.
        SeeAll(200);
        while (Trace(cache, 10, 200).Count > 0) { }
        cache.Disturb(0, new Vector3(2, 1, 1), 1f, gradual: true);
        Assert.InRange(ProbeCache.Share(cache.Find(near)!.Passes), 0.05f, 0.25f);
        cache.Forget(3);
        Assert.Null(cache.Find(ship));
        Assert.Equal([ship], cache.Gone);
    }

    [Fact]
    public void AChangeReachesEveryLevelAfterOthersWereForgotten()
    {
        var cache = new ProbeCache(100, Rules);
        var place = new Vector3(100, 5, -60);
        var keys = Enumerable.Range(0, ProbeTable.Levels).Select(level => ProbeKey.At(1, level, place)).ToList();
        cache.See(ProbeKey.At(2, 0, place), pixel: true, 0);
        foreach (var key in keys) cache.See(key, pixel: true, 0);
        while (Trace(cache, 10, 0).Count > 0) { }
        cache.Forget(2);
        cache.Disturb(1, place + new Vector3(5000, 0, 0), 100f, gradual: false);
        cache.Disturb(2, place, 100f, gradual: false);
        Assert.Empty(Trace(cache, 10, 0));
        // As far off as it reaches, from the smallest to more than there are chunks for.
        foreach (float reach in new[] { 0.5f, 30f, 3000f })
        {
            cache.Disturb(1, place + new Vector3(reach * 0.99f, 0, 0), reach, gradual: false);
            Assert.Equal(keys.ToHashSet(), Trace(cache, 10, 0).Select(c => c.Key).ToHashSet());
            while (Trace(cache, 10, 0).Count > 0) { }
        }
    }

    [Fact]
    public void MuchNewGroundIsWorkedOffOverFramesTheNearestFirst()
    {
        var changes = new GroundChanges();
        for (uint i = 1; i <= 10; i++) changes.Add(new GroundChange(i, 0, new Vector3(110 - i * 10f, 0, 0), 1f));
        changes.Add(new GroundChange(11, 5, Vector3.Zero, 1f)); // nothing of that space is in sight
        var done = new List<uint>();
        void Frame(int checks) => changes.Work(checks, space => space == 0 ? Vector3.Zero : null, change => { done.Add(change.Mesh); return 100; });
        Frame(250);
        Assert.Equal([10u, 9u, 8u], done);
        Frame(1); // always at least one
        Assert.Equal(7u, done[^1]);
        // Ground that isn't drawn any more is dropped.
        changes.Keep(new HashSet<uint> { 1, 2, 11 });
        Frame(1000);
        Assert.Equal([2u, 1u, 11u], done[4..]);
        Assert.Equal(0, changes.Count);
    }

    [Fact]
    public void AChangeLooksOnlyThroughWhatIsNearIt()
    {
        var cache = new ProbeCache(4000, Rules);
        for (int i = 0; i < 1000; i++)
        {
            cache.See(new ProbeKey(0, 0, i % 32, 0, i / 32), pixel: true, 0);
            cache.See(new ProbeKey(0, 0, 10000 + i % 32, 0, i / 32), pixel: true, 0);
        }
        // Wide ground between two places that are known, as two mouths of a wormhole on one planet.
        Assert.InRange(cache.Disturb(0, new Vector3(20000, 0, 0), 5000f, gradual: false), 0, 50);
        Assert.True(cache.Disturb(0, new Vector3(0, 0, 0), 5000f, gradual: false) >= 1000);
    }

    [Fact]
    public void EveryoneGetsATurn()
    {
        var cache = new ProbeCache(200, Rules);
        for (int i = 0; i < 100; i++) cache.See(new ProbeKey(0, 0, i, 0, 0), pixel: true, 0);
        // Something moves next to the camera all the time, and there is room for only a few.
        for (int frame = 0; frame < 100 * Rules.Passes; frame++)
        {
            cache.Disturb(0, Vector3.Zero, 10f, gradual: true);
            Trace(cache, 4, 0);
        }
        Assert.True(cache.Find(new ProbeKey(0, 0, 99, 0, 0))!.Passes >= Rules.Passes);
    }

    [Fact]
    public void WhatWasNotUsedForLongestMakesRoom()
    {
        var cache = new ProbeCache(32, Rules);
        for (int i = 0; i < 32; i++) cache.See(new ProbeKey(0, 0, i, 0, 0), pixel: true, i * 0.01);
        // All of it is in use, so there is no room.
        Assert.Null(cache.See(new ProbeKey(0, 0, 40, 0, 0), pixel: true, 0.5));
        cache.See(new ProbeKey(0, 0, 0, 0, 0), pixel: true, 10);
        Assert.NotNull(cache.See(new ProbeKey(0, 0, 40, 0, 0), pixel: true, 10));
        Assert.Equal([new ProbeKey(0, 0, 1, 0, 0), new ProbeKey(0, 0, 2, 0, 0)], cache.Gone);
        Assert.NotNull(cache.Find(new ProbeKey(0, 0, 0, 0, 0)));
    }

    [Fact]
    public void TheTableFollowsTheCameraAndTheChunksStay()
    {
        var (cache, table) = (new ProbeCache(100, Rules), new ProbeTable());
        var key = ProbeKey.At(7, 0, new Vector3(-3, 2, 9));
        var chunk = cache.See(key, pixel: true, 0)!;
        table.Place(1, 7, Vector3.Zero, cache);
        int entry = ProbeTable.Entry(1, 0, key.X, key.Y, key.Z);
        Assert.Equal(0u, table.Entries[entry]);
        Trace(cache, 1, 0);
        table.Set(key, chunk.Slot);
        Assert.Equal((uint)chunk.Slot + 1, table.Entries[entry]);
        Assert.Single(table.Changed);

        var (spaces, bases) = (new int[ProbeTable.Frames], new (int, int, int)[ProbeTable.Frames * ProbeTable.Levels]);
        table.Copy(spaces, bases);
        Assert.Equal(key, ProbeTable.Read(entry, spaces, bases));

        table.Changed.Clear();
        table.Place(1, 7, new Vector3(20, 0, -9), cache); // still in the window: nothing to send
        Assert.Empty(table.Changed);
        Assert.Equal((uint)chunk.Slot + 1, table.Entries[entry]);
        table.Place(1, 7, new Vector3(500, 0, 0), cache);
        Assert.Equal(0u, table.Entries[entry]);
        table.Place(1, 7, Vector3.Zero, cache);
        Assert.Equal((uint)chunk.Slot + 1, table.Entries[entry]);
        table.Place(1, 8, Vector3.Zero, cache);
        Assert.Equal(0u, table.Entries[entry]);
    }

    /// <summary>Two mouths of a wormhole can be on one planet: then the same space is seen from two places.</summary>
    [Fact]
    public void OneSpaceHasAWindowAtBothEndsOfAWormhole()
    {
        var (cache, table) = (new ProbeCache(100, Rules), new ProbeTable());
        Vector3 there = new(5000, 0, 0);
        ProbeKey near = ProbeKey.At(0, 0, Vector3.One), far = ProbeKey.At(0, 0, there);
        table.Place(0, 0, Vector3.Zero, cache);
        table.Place(ProbeTable.Sights, 0, there, cache);
        foreach (var key in new[] { near, far }) cache.See(key, pixel: true, 0);
        foreach (var chunk in Trace(cache, 10, 0)) table.Set(chunk.Key, chunk.Slot);
        uint At(int frame, ProbeKey key) => table.Entries[ProbeTable.Entry(frame, 0, key.X, key.Y, key.Z)];
        Assert.True(table.Holds(0, near) && !table.Holds(0, far) && table.Holds(ProbeTable.Sights, far) && !table.Holds(ProbeTable.Sights, near));
        Assert.Equal((uint)cache.Find(near)!.Slot + 1, At(0, near));
        Assert.Equal((uint)cache.Find(far)!.Slot + 1, At(ProbeTable.Sights, far));
        // A window that jumps drops all it had and takes what is known where it lands.
        table.Changed.Clear();
        table.Place(0, 0, there, cache);
        Assert.Equal(1, table.Entries.AsSpan(0, ProbeTable.Size / ProbeTable.Frames).ToArray().Count(e => e != 0));
        Assert.Equal((uint)cache.Find(far)!.Slot + 1, At(0, far));
        Assert.InRange(table.Changed.Count, 1, 2);
    }

    [Fact]
    public void TheSkyIsBlueByDayRedderAtDuskAndDarkAtNight()
    {
        var optics = AtmosphereOptics.Of(new PlanetComponent { Radius = 6_371_000 }, new AtmosphereComponent());
        SkyLight At(float degrees)
        {
            float a = degrees * MathF.PI / 180f;
            return SkyLight.Of(new SkyView(optics, default, new Vector3(0, optics.Ground + 10f, 0), new Vector3(MathF.Cos(a), MathF.Sin(a), 0), new Vector3(2.5f * MathF.PI)), null);
        }
        var (noon, dusk, night) = (At(60), At(1), At(-15));
        Assert.True(noon.Radiance.Z > noon.Radiance.X * 1.3f, $"{noon}");
        Assert.InRange(noon.Radiance.Y, 0.15f, 1f);
        Assert.InRange(dusk.Radiance.Y, noon.Radiance.Y * 0.05f, noon.Radiance.Y * 0.7f);
        Assert.True(dusk.SunShare.X > dusk.SunShare.Z * 3f, $"{dusk}");
        Assert.InRange(night.Radiance.Y, 0.0005f, 0.01f);
        Assert.Equal(Vector3.Zero, night.SunShare);
        Assert.Equal(SkyLight.Plain, SkyLight.Of(null, null));
    }
}

/// <summary>Bounced light in the running game.</summary>
public sealed class BounceLightPlayTests(BounceLightRun fixture) : IClassFixture<BounceLightRun>
{
    [Fact] public void AClosedRoomHasNoSkyAndLampsLightIt() { fixture.Run.Assert("load"); fixture.Run.Assert("room"); }

    [Fact] public void TheCheaperSettingDrawsAndEveryPartIsTimed() => fixture.Run.Assert("timers");

    [Fact] public void AHoleLetsTheSkyIn() => fixture.Run.Assert("hole");

    [Fact] public void AWormholeLetsALampsLightThrough() => fixture.Run.Assert("mouth");

    [Fact] public void TheFarSideOfAWormholeIsLitByWhatBouncesThere() => fixture.Run.Assert("beyond");

    [Fact] public void ALampShinesThroughAWormhole() => fixture.Run.Assert("shine");

    [Fact] public void ALampThatGoesOutTakesItsLightAlong() => fixture.Run.Assert("lamp");

    [Fact] public void OnlyWhatIsSeenHasProbesAndTheyCostNothingOnceDone() => fixture.Run.Assert("seen");
}

public sealed class BounceLightRun
{
    public readonly ScenarioRun Run = new("light", ScenarioRun.Timeout(4));
}
