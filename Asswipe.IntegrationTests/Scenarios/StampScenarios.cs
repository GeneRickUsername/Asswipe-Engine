using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Plays the Solar map: levels stamped on its planet, in the air and in orbit, and a moon to stand on.</summary>
[Scenario("stamps", Small = true)]
public static class StampScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    static int Count(int stamp)
    {
        int found = 0;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MapEntityComponent>(), (Entity e) => { if (e.Get<MapEntityComponent>().Stamp == stamp) found++; });
        return found;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        var spaces = Sys<SpaceSystem>();
        var ships = Sys<ShipSystem>();
        var stamps = Sys<LevelStampSystem>();
        var gravity = Sys<GravitySystem>();
        // Nothing here looks at the picture, so draw as little of it as there is.
        var graphics = Sys<GraphicsSettingsSystem>().Current;
        graphics.Quality = GraphicsQuality.Low;
        foreach (var effect in GraphicsSettings.Effects) effect.Set(graphics, false);
        IoCManager.Resolve<AtmospherePass>().Quality = SkyQuality.Off;
        bool playing = sp.Play("Solar");
        foreach (var _ in Wait(0.5f)) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player.IsAlive() && player.Get<CombatMovementComponent>().Grounded, $"{sp.LastError}, player at {(player.IsAlive() ? player.Get<TransformComponent>().Position : default)}");
        if (!playing || !player.IsAlive()) yield break;

        var all = stamps.All();
        Entity Of(string level) => all.FirstOrDefault(e => e.Get<LevelStampComponent>().Level == level, Entity.Null);
        LevelStampStateComponent State(string level) => Of(level).Get<LevelStampStateComponent>();
        Report.Check("asleep", all.Count >= 4 && Of("Arena") != Entity.Null && Of("Dock") != Entity.Null && Of("Station") != Entity.Null && Of("Ring") != Entity.Null && !State("Ring").Loaded, string.Join(", ", all.Select(e => $"{e.Get<LevelStampComponent>().Level} {e.Get<LevelStampStateComponent>().Loaded}")));

        // Wake the surface stamps explicitly (on the 60 km Home planet they lie far from the default town spawn).
        stamps.Load(Of("Arena"), out _);
        stamps.Load(Of("Dock"), out _);
        for (int i = 0; i < 3; i++) yield return null;

        // Locked: in the planet's own space, its floor flat to the pull, and nothing of it under the ground.
        var arena = State("Arena");
        Vector3 up = Vector3.Transform(Vector3.UnitY, arena.Turn);
        Vector3 pull = gravity.At(arena.At);
        bool hit = ScenarioApp.C.WorldQuery.RaycastWorld(arena.At + (up * 1.5f).ToDouble(), -up, 5f, out var floor);
        Report.Check("locked", arena.Slot == 0 && Vector3.Dot(up, -Vector3.Normalize(pull)) > 0.9999f && hit && MathF.Abs(floor.Distance - 1.5f) < 0.02f && Count(arena.Id) > 5, $"space {arena.Slot}, up {up} against {pull}, floor {floor.Distance - 1.5f:0.000} m off, {Count(arena.Id)} things");
        Report.Check("ship", ships.Slots.Any(s => MapSystem.StampOf(spaces.EntityOf(s)) == 0 && ships.Around(s) == 0), "solar brought its moored ship spaces");

        // To a level that is locked, and to one in orbit.
        bool went = stamps.TryEntrance(Of("Arena"), out var to, out string error);
        spaces.Cross(player, to, Quaternion.Identity);
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("go.arena", went && stamps.Holds(State("Arena"), player.Get<TransformComponent>().Position) && player.Get<CombatMovementComponent>().Grounded, error);
        Report.Check("occupied", !stamps.Remove(Of("Arena"), out error), error);

        went = stamps.TryEntrance(Of("Station"), out to, out error);
        Report.Check("orbit.loads", went, error);
        if (!went) yield break;
        spaces.Cross(player, to, Quaternion.Identity);
        int slot = State("Station").Slot;
        var clock = ScenarioApp.C.NetworkMessageManager.Clock;
        yield return null;
        var (was, since) = (ships.MotionOf(slot)!.Value, clock.Now.TotalSeconds);
        foreach (var _ in Wait(0.4f)) yield return null;
        var homeEnt = Sys<SolarBodySystem>().PlanetOf("Home");
        var homePos = homeEnt.Get<TransformComponent>().Position;
        double homeR = homeEnt.Get<Asswipe.Shared.Components.Planet.PlanetComponent>().Radius;
        double stationHeight = Of("Station").Get<LevelStampComponent>().Height;
        double stationSpeed = stamps.RoundSpeed("Home", stationHeight);
        var now = ships.MotionOf(slot)!.Value;
        double passed = clock.Now.TotalSeconds - since, high = (now.Position - homePos).Length - homeR;
        // The ground turns under it by some 15..35 m/s on a 60 km world, so orbit speed is in the rotating frame.
        Report.Check("orbit", Math.Abs(high - stationHeight) < Math.Max(50, stationHeight * 0.05) && Math.Abs(now.Velocity.Length - stationSpeed) < Math.Max(15, stationSpeed * 0.08) && Math.Abs((now.Position - was.Position).Length - now.Velocity.Length * passed) < Math.Max(60, now.Velocity.Length * 0.25) * passed, $"{high:0.0} m high (want {stationHeight:0}) at {now.Velocity.Length:0.0} m/s (want {stationSpeed:0.0}), went {(now.Position - was.Position).Length:0} m in {passed:0.00} s");
        Report.Check("orbit.floats", spaces.SlotOf(player) == slot && gravity.At(player.Get<TransformComponent>().Position).Length() < 0.01f, $"in space {spaces.SlotOf(player)}, pulled by {gravity.At(player.Get<TransformComponent>().Position)}");

        // The ring goes round a moon, which gets its ground now, and it spins.
        went = stamps.TryEntrance(Of("Ring"), out to, out error);
        var nearMoon = Sys<SolarBodySystem>().PlanetOf("NearMoon");
        Report.Check("moon.opens", went && nearMoon != Entity.Null, error);
        if (!went) yield break;
        for (int i = 0; i < 3; i++) yield return null;
        int moon = ships.Around(State("Ring").Slot);
        double far = ships.MotionOf(moon)!.Value.Position.Length;
        double moonR = nearMoon.Get<Asswipe.Shared.Components.Planet.PlanetComponent>().Radius;
        float moonPull = gravity.At(spaces.Map.Middle(moon) + new Vector3D<double>(0, moonR + 20, 0)).Y;
        Report.Check("moon", ships.Around(moon) == 0 && Math.Abs(far - 400000) < 62000 && Math.Abs(moonPull + 0.2988f) < 0.015f, $"space {moon}, {far:0} m away, pulls {moonPull:0.0000} g at {moonR + 20:0} m");
        Report.Check("spin", MathF.Abs(gravity.At(to).Length() - 0.12f) < 0.05f, $"{gravity.At(to).Length():0.00} g on the floor of the ring");

        // One made by hand, a path that hits the ground, and taking one away.
        var spot = new TransformComponent { Position = new Vector3D<double>(0, 30, -20) };
        var made = stamps.Make(new LevelStampComponent { Level = "Dock" }, spot, mapInit: true, out error);
        int id = made == Entity.Null ? -1 : made.Get<LevelStampStateComponent>().Id;
        Report.Check("make", made != Entity.Null && Count(id) > 3, error);
        var falls = stamps.Make(new LevelStampComponent { Level = "Dock", On = "Home", Height = 200, Velocity = new Vector3(50, 0, 0) }, new TransformComponent(), mapInit: true, out error);
        Report.Check("falls", falls == Entity.Null && error.Contains("hits"), error);
        var itself = stamps.Make(new LevelStampComponent { Level = "Solar" }, spot, mapInit: true, out error);
        Report.Check("itself", itself == Entity.Null, error);
        bool gone = made != Entity.Null && stamps.Remove(made, out error);
        for (int i = 0; i < 3; i++) yield return null;
        Report.Check("remove", gone && Count(id) == 0, $"{error} {Count(id)} left");

        // The menu does the same: a part, a thing, and a level sent round the planet.
        var menu = Sys<SpawnMenuSystem>();
        var levels = Sys<SpawnLevelsSystem>();
        menu.Open(SpawnTab.Parts);
        for (int i = 0; i < 2; i++) yield return null;
        bool open = menu.IsOpen;
        var upright = new SpawnSpot(new Vector3D<double>(6, 0, 6), Quaternion.Identity);
        menu.PickPart(ScenarioApp.C.PrototypeManager.TryIndex<SpawnPartPrototype>("Wall")!);
        bool put = menu.Placing && !menu.IsOpen && menu.PutHere(upright);
        menu.PickThing("Battery");
        put &= menu.PutHere(upright);
        menu.Stop();
        int walls = 0, batteries = 0;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<SpawnedFromComponent, TransformComponent>(), (ref SpawnedFromComponent from, ref TransformComponent t) =>
        {
            if ((t.Position - upright.At).Length > 3) return;
            if (from.Prototype == "MapWall" && Math.Abs(t.Position.Y - 2) < 0.01) walls++;
            if (from.Prototype == "Battery") batteries++;
        });
        Report.Check("menu.places", open && put && walls == 1 && batteries == 1, $"open {open}, {walls} walls, {batteries} batteries, {menu.Said}");

        menu.Open(SpawnTab.Levels);
        for (int i = 0; i < 2; i++) yield return null;
        int rows = levels.Form.Rows.Count;
        double orbitHeight = 5000;
        double expectedSpeed = stamps.RoundSpeed("Home", orbitHeight);
        (levels.Form.What.Level, levels.Form.What.On, levels.Form.What.Height) = ("Station", "Home", orbitHeight);
        levels.Handle("stamp:round", menu.Target);
        int before = stamps.All().Count;
        levels.Handle("stamp:make", menu.Target);
        for (int i = 0; i < 2; i++) yield return null;
        var sent = stamps.All()[^1];
        var path = new List<Vector3D<double>>();
        Report.Check("menu.stamps", rows > 6 && stamps.All().Count == before + 1 && sent.Get<LevelStampComponent>() is { Moves: true } madeStamp && Math.Abs(madeStamp.Height - orbitHeight) < 1 && Math.Abs(madeStamp.Velocity.X - expectedSpeed) < 2.0
            && stamps.TryPreview(levels.Form.What, new TransformComponent(), 48, path, out _, out _, out _, out _, out _) && path.Count == 49 && path.All(p => Math.Abs((p - homePos).Length - (homeR + orbitHeight)) < 5),
            $"{rows} rows, {stamps.All().Count} stamps, {sent.Get<LevelStampComponent>().Velocity.X:0.0} m/s (want {expectedSpeed:0.0}), {path.Count} points of its path");
        menu.Close();

        // Loading again leaves nothing of the stamps behind.
        sp.Leave();
        for (int i = 0; i < 3; i++) yield return null;
        int left = 0;
        ScenarioApp.C.World.Query(new QueryDescription().WithAny<MapEntityComponent, LevelStampComponent, RailsComponent>(), (Entity e) => left++);
        Report.Check("reload", left == 0 && !spaces.Map.Several, $"{left} left, spaces {string.Join(" ", spaces.Map.Open)}");
    }
}
