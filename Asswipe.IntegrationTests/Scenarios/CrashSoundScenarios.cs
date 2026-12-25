using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Drops crates and an item on the pad of the Dock map, and runs its shuttle into things, with the player beside it and aboard.</summary>
[Scenario("crash-sounds", Small = true)]
public static class CrashSoundScenarios
{
    /// <summary>Plays on without drawing, which is slow on a machine with no graphics card.</summary>
    static void Play(double seconds)
    {
        const float step = BepuPhysicsSystem.FixedStep;
        var systems = ScenarioApp.C.SystemRegistry;
        // The script is itself run by a system of the first phase.
        var script = ScenarioDriverSystem.Script;
        ScenarioDriverSystem.Script = null;
        for (int i = 0; i < seconds / step; i++)
        {
            systems.RunPrePhysics(step);
            systems.RunMain(step);
            systems.RunPhysics(step);
            systems.RunPostPhysics(step);
        }
        ScenarioDriverSystem.Script = script;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, spaces, ships) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<SpaceSystem>(), ScenarioApp.Sys<ShipSystem>());
        IoCManager.Resolve<BounceLightPass>().Enabled = false; // as in OceanScenarios
        bool playing = sp.PlayOnGround("Dock");
        for (int i = 0; i < 20; i++) yield return null;
        var player = sp.PlayerEntity;
        int ship = ships.Slots.FirstOrDefault(-1);
        Report.Check("load", playing && player.IsAlive() && ship > 0, $"{sp.LastError} ship is space {ship}");
        if (!player.IsAlive() || ship <= 0) yield break;

        var world = ScenarioApp.C.World;
        var heard = ScenarioApp.Sys<KnockSoundSystem>().Recent;
        string Heard() => string.Join(", ", heard.Select(k => $"{k.Thing.ID} on {k.Against.ID} {k.Volume:0.00}"));
        Entity Crate(double x, double y, double z) => world.Create(
            new TransformComponent { Position = new(x, y, z), Rotation = Quaternion.Identity, Scale = Vector3.One },
            new RigidBodyComponent { ShapeKind = RigidBodyShapeKind.Box, MotionKind = RigidBodyMotionKind.Dynamic, Dimensions = new Vector3(0.5f), Mass = 10f });

        // One crate, which then lies still.
        heard.Clear();
        var crate = Crate(8, 2.5, 8);
        Play(2);
        Report.Check("crate", heard.Count > 0 && heard[0].Volume > 0.5f && heard[0].Thing.ID == "Metal" && heard[0].Against.ID == "Concrete" && Math.Abs(heard[0].Point.Y) < 0.2, Heard());
        heard.Clear();
        Play(1);
        Report.Check("rests", heard.Count == 0, Heard());

        // Another one on top of it.
        Crate(8.05, 3, 8);
        Play(0.8);
        Report.Check("crates", heard.Any(k => k.Thing.ID == "Metal" && k.Against.ID == "Metal"), Heard());

        // Forty at once.
        heard.Clear();
        for (int i = 0; i < 40; i++) Crate(-12 + i % 8 * 2, 2 + i / 8 * 0.1, 8 + i / 8 * 2);
        Play(1);
        Report.Check("pile", heard.Count is > 3 and <= 26, $"{heard.Count} knocks");

        // An item that doesn't tumble.
        Play(2);
        heard.Clear();
        world.Create(new TransformComponent { Position = new(5, 1.2, 10), Rotation = Quaternion.Identity, Scale = Vector3.One }, new ItemComponent(),
            new FloorItemComponent { Falling = true, To = new Landing(new(5, 0, 10), Vector3.UnitY), Gravity = 9.81f });
        Play(0.3);
        bool early = heard.Count > 0;
        Play(0.7);
        Report.Check("item", !early && heard.Count == 1 && heard[0].Against.ID == "Concrete", Heard());

        // The shuttle: dropped on the pad and flown into the tower, seen from the pad, and once more from aboard.
        var crashes = ScenarioApp.Sys<ShipCrashSoundSystem>();
        ShipMotion At(double y, double z, Vector3D<double> velocity) => new(new(0, y, z), Quaternion<double>.Identity, velocity, default, default);
        ships.Set(ship, At(2.5, 0, default));
        Play(2);
        Report.Check("ship.lands", crashes.Last.Speed is > 3f and < 9f, $"{crashes.Last.Speed:0.0} m/s");
        float landed = crashes.Last.Speed;
        ships.Set(ship, At(0.42, 0, new(0, 6, 0)));
        Play(0.4);
        Report.Check("ship.lift", crashes.Last.Speed == landed, $"{crashes.Last.Speed:0.0} m/s");
        ships.Set(ship, At(6, -30, new(0, 0, -20)));
        Play(2);
        Report.Check("ship.outside", MathF.Abs(crashes.Last.Speed - 20f) < 1f && !crashes.Last.Aboard && crashes.Last.Sound?.Outside.Id == "ShipWreck", $"{crashes.Last}");

        // Sliding along the pad, away from its step, until it lies still, and flying over it.
        var scrapes = ScenarioApp.Sys<ShipScrapeSoundSystem>().Scrapes;
        string Scraping() => string.Join(", ", scrapes.Values.Select(s => $"{s.Sound} {s.Level:0.00} aboard {s.Aboard}")) + $" at {ships.MotionOf(ship)!.Value.Velocity.Length:0.0} m/s";
        ships.Set(ship, At(0.42, -8, new(8, 0, 0)));
        Play(0.4);
        Report.Check("scrape.outside", scrapes.TryGetValue(ship, out var scrape) && scrape.Level > 0.2f && scrape.Sound.Id == "ScrapeStone", Scraping());
        Play(3);
        Report.Check("scrape.stops", scrapes.Count == 0, Scraping());
        ships.Set(ship, At(4, 0, new(8, 0, 0)));
        Play(0.4);
        Report.Check("scrape.flying", scrapes.Count == 0, Scraping());

        // From near the tower, since the pad pulls it down on the way.
        ships.Set(ship, At(12, -48, default));
        spaces.Cross(player, spaces.Map.Middle(ship) + new Vector3D<double>(0, 0.05, 1), Quaternion.Identity);
        Play(0.5);
        ships.Set(ship, At(12, -48, new(0, 0, -8)));
        Play(1.5);
        Report.Check("ship.aboard", MathF.Abs(crashes.Last.Speed - 8f) < 1f && crashes.Last.Aboard && crashes.Last.Sound?.Aboard.Id == "HullCrash", $"{crashes.Last}, player in space {spaces.SlotOf(player)}");
        ships.Set(ship, At(0.42, -8, new(8, 0, 0)));
        Play(0.4);
        Report.Check("scrape.aboard", scrapes.TryGetValue(ship, out scrape) && scrape.Aboard && scrape.Sound.Id == "HullScrape" && scrape.Level > 0.2f, Scraping());
        sp.Leave();
    }
}
