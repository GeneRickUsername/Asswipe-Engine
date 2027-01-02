using System.Collections;
using System.Diagnostics;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Items;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Skills;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Swims in the sea of the Sky map with every stroke, dives, leaps out, and stands up at the shore.</summary>
[Scenario("swim", Small = true)]
public static class SwimScenarios
{
    /// <summary>Plays on without drawing, advancing the network clock virtually so waves advance without wall-clock sleeps.</summary>
    static void Play(double seconds, Action? each = null)
    {
        var systems = ScenarioApp.C.SystemRegistry;
        var clock = ScenarioApp.C.NetworkMessageManager.Clock;
        const float step = BepuPhysicsSystem.FixedStep;
        for (int i = 0; i < seconds / step; i++)
        {
            clock.AdvanceVirtual(step);
            systems.RunMain(step);
            systems.RunPhysics(step);
            systems.RunPostPhysics(step);
            each?.Invoke();
        }
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, ground, seas) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<GroundSystem>(), ScenarioApp.Sys<SeaSystem>());
        IoCManager.Resolve<BounceLightPass>().Enabled = false; // as in OceanScenarios
        sp.Play("Sky");
        for (int i = 0; i < 10; i++) yield return null;
        var planet = ground.Nearest(default, out var frame);
        var shape = ground.Of(planet.Get<PlanetComponent>());
        double level = SeaSystem.Level(planet.Get<PlanetComponent>(), shape);
        var here = Vector3D.Normalize(frame.In(default));
        var random = new Random(3);
        double Depth(Vector3D<double> way) => level - shape.Radius - shape.At(way).Height;
        Vector3D<double> Find(double from, double to) => Enumerable.Range(0, 40000).Select(_ => Vector3D.Normalize(here + new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)))
            .Where(d => Depth(d) > from && Depth(d) < to).MaxBy(d => Vector3D.Dot(d, here));
        var player = sp.PlayerEntity;
        void Put(Vector3D<double> way, double height)
        {
            var stands = Quaternion.Normalize(QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, Vector3.Normalize(frame.OutWay(way).ToFloat())));
            ScenarioApp.Sys<SpaceSystem>().Cross(player, frame.Out(way * (shape.Radius + height)), Quaternion.Concatenate(Quaternion.Conjugate(player.Get<TransformComponent>().Rotation), stands));
            player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        }
        MovementMode Mode() => player.Get<CombatMovementComponent>().Mode;
        SeaPoint Sea() => seas.At(player.Get<TransformComponent>().Position, true) ?? default;
        // Where a part of the body points, as the body sees it: +Y is up, +Z ahead and +X left.
        Vector3 Way(string from, string to)
        {
            var bones = SkeletonHierarchy.BoneMap(player);
            Vector3D<double> At(string bone) => SkeletonHierarchy.ComputeWorldMatrix(bones[bone]).GetTranslation();
            return Vector3.Transform(Vector3.Normalize((At(to) - At(from)).ToFloat()), Quaternion.Conjugate(player.Get<TransformComponent>().Rotation));
        }
        Vector3 Through() => Vector3.Transform(player.Get<CombatMovementComponent>().Velocity - Sea().Speed, Quaternion.Conjugate(player.Get<TransformComponent>().Rotation));

        // Every key of every stroke, and how far its hands and feet end up from where they should.
        var baked = ScenarioApp.Sys<AnimationEvaluationSystem>().GetBakedPoses(player);
        var poses = new[] { "Tread", "Breast", "Side" }.SelectMany(id => ScenarioApp.C.PrototypeManager.TryIndex<SwimStrokePrototype>(id)!.Keys).Select(k => k.Pose).Distinct().ToList();
        var reach = poses.Select(id => (Id: id.Id, Baked: baked?.Get(id))).ToList();
        Report.Check("poses", poses.Count == 7 && reach.All(p => p.Baked is { SolvedEffectors: 4, EffectorError: < 0.05f }), string.Join(", ", reach.Select(p => $"{p.Id} {p.Baked?.SolvedEffectors} within {p.Baked?.EffectorError:0.00} m")));

        // A master stays up, so that no roll gets in the way of what comes first.
        ScenarioApp.Sys<SkillSystem>().Practice(player, "Swimming", 1);
        player.Set(new SkillsComponent { Skills = new() { ["Swimming"] = 100 } });
        var deep = Find(15, 100);
        Put(deep, level - shape.Radius - 1);
        for (int i = 0; i < 3; i++) yield return null;
        Play(3);
        float low = float.MaxValue, high = float.MinValue;
        // A steep wave washes over it now and then, but most of the time its head is out.
        int all = 0, dry = 0;
        Play(3, () => { float now = -Sea().Over; (low, high) = (MathF.Min(low, now), MathF.Max(high, now)); all++; if (now < 1.7f) dry++; });
        Report.Check("treads", Mode() == MovementMode.Swim && low > 1.2f && dry > all * 0.7f && Way("hips", "head").Y > 0.9f, $"{Mode()}, its feet {low:0.00} to {high:0.00} m deep, its head out {dry * 100 / all}% of the time, upright {Way("hips", "head").Y:0.00}");

        void Hold(Key key, double seconds) { Input.InjectKey(key, true); Play(seconds); }
        Hold(Key.W, 3);
        Vector3 through = Through(), head = Way("hips", "head"), chest = Way("shoulder.R", "shoulder.L");
        Report.Check("breast", through.Z > 1f && head.Z > 0.85f && MathF.Abs(chest.X) > 0.8f, $"{through:0.00} m/s, its head points {head:0.00}, its shoulders {chest:0.00}, {-Sea().Over:0.00} m deep");
        Input.InjectKey(Key.W, false);
        Hold(Key.D, 3);
        (through, head, chest) = (Through(), Way("hips", "head"), Way("shoulder.R", "shoulder.L"));
        bool right = through.X < -0.8f && head.X < -0.8f && chest.Y > 0.8f;
        string how = $"right: {through:0.00} m/s, its head points {head:0.00}, its shoulders {chest:0.00}";
        Input.InjectKey(Key.D, false);
        Hold(Key.A, 3);
        (through, head, chest) = (Through(), Way("hips", "head"), Way("shoulder.R", "shoulder.L"));
        Report.Check("side", right && through.X > 0.8f && head.X > 0.8f && chest.Y < -0.8f, $"{how}; left: {through:0.00} m/s, {head:0.00}, {chest:0.00}");
        Input.InjectKey(Key.A, false);

        player.Get<AimComponent>().Pitch = -1.1f;
        Hold(Key.W, 4);
        float dived = -Sea().Over;
        Report.Check("dives", dived > 4f && Way("hips", "head").Y < -0.4f, $"{dived:0.0} m deep, its head points {Way("hips", "head"):0.00}");
        Input.InjectKey(Key.W, false);
        player.Get<AimComponent>().Pitch = 0f;
        Play(12);
        Report.Check("rises", Mode() == MovementMode.Swim && MathF.Abs(-Sea().Over - 1.5f) < 0.3f, $"{-Sea().Over:0.00} m deep");
        player.Get<CombatMovementComponent>().Intent.Jump = true;
        float highest = float.MinValue;
        bool flew = false;
        Play(2, () => { highest = MathF.Max(highest, Sea().Over); flew |= Mode() == MovementMode.Airborne; });
        Report.Check("leaps", flew && highest > -1.2f && Mode() == MovementMode.Swim, $"its feet got to {-highest:0.00} m deep, then {Mode()}");

        var (heard, ears, surf) = (ScenarioApp.Sys<WaterSoundSystem>().Heard, ScenarioApp.Sys<SoundWaterSystem>(), ScenarioApp.Sys<SurfSoundSystem>());
        int Times(string sound) => heard.GetValueOrDefault(sound);
        Report.Check("strokes-heard", Times("SwimStroke") > 5 && Times("SwimUnder") > 0, $"{string.Join(", ", heard.Select(h => $"{h.Key} {h.Value}"))}; ear {ears.Ear:0.00} under");
        Report.Check("open-sea", surf.Open > 0.05f && surf.Crests > 0, $"{surf.Open:0.00} loud, {surf.Crests} crests, {surf.Shores.Count} shores");
        Put(deep, level - shape.Radius + 1.2);
        Play(1.5);
        var stone = ScenarioApp.Sys<BuoyancySystem>().Splashes;
        int splashes = Times("SplashBig");
        stone.Add((player.Get<TransformComponent>().Position, 6f, 500f));
        Play(0.1);
        Report.Check("splashes", Times("Splash") > 0 && Times("SplashBig") == splashes + 1, $"{Times("Splash")} small");

        // What it wears weighs it down.
        var weights = ScenarioApp.Sys<WeightSystem>();
        var armor = ScenarioApp.Sys<ArmorPieceSystem>();
        float before = weights.Carried(player);
        var plate = armor.Equip(player, "SteelBreastplate");
        float steel = weights.Of(plate), with = weights.Carried(player);
        armor.StripAll(player);
        float sword = weights.Of(ScenarioApp.C.PrototypeManager.SpawnFromPrototype("SwordItem"));
        Report.Check("weighs", steel > 1f && MathF.Abs(sword - 1.5f) < 0.01f && MathF.Abs(with - before - steel) < 0.01f && weights.Carried(player) <= before, $"a sword of {sword:0.0} kg, a breastplate of {steel:0.0} kg: {before:0.0} kg to {with:0.0} kg, {string.Join(", ", new[] { "SteelHelmet", "ChitinCuirass", "PressureSuit" }.Select(id => { var p = armor.Equip(player, id); float kg = weights.Of(p); armor.StripAll(player); return $"{id} {kg:0.0} kg"; }))}");

        // Rolls: a master stays up and learns from it, someone who never swam goes under sooner or later.
        var checks = ScenarioApp.Sys<SwimCheckSystem>();
        bool stayed = checks.Roll(player);
        int learnt = player.Get<SkillsComponent>().ExperienceOf("Swimming");
        player.Set(new SkillsComponent());
        int rolls = 1;
        while (rolls < 200 && checks.Roll(player)) { rolls++; player.Set(new SkillsComponent()); }
        ref var swims = ref player.Get<SwimmingComponent>();
        Report.Check("skill", stayed && learnt > 0 && swims.Sinking && player.Get<SkillsComponent>().ExperienceOf("Swimming") > 0, $"stayed up {stayed}, learnt {learnt}; unskilled, roll {rolls} failed");

        // Under water it holds its breath, which lasts three minutes at rest and much less while it flails.
        swims.Since = -1000f;
        player.Get<BreathingComponent>().Held = 1f;
        Play(6);
        var breath = player.Get<BreathingComponent>();
        float oxygen = player.Get<CirculationComponent>().Oxygen, depth = -Sea().Over;
        var arm = Way("chest", "hand.L");
        Play(0.4);
        float under = ears.Ear;
        int bubbles = Times("Bubbles"), gasps = Times("Gasp");
        bool flails = Vector3.Distance(arm, Way("chest", "hand.L")) > 0.2f;
        Report.Check("sinks", Mode() == MovementMode.Swim && depth > 3f && flails, $"{depth:0.0} m deep, flails {flails}");
        Report.Check("holds", breath is { Holding: true, AirShare: 0f, Held: < 0.97f and > 0.5f } && oxygen > 0.7f, $"{breath.Held:0.00} left for {breath.HeldSeconds:0} s, breathing {breath.Wants:0.0} L a minute, oxygen {oxygen:0.00}");
        player.Get<BreathingComponent>().Held = 0f;
        Play(3);
        breath = player.Get<BreathingComponent>();
        Report.Check("drowns", breath is { Holding: false, Share: 0f } && player.Get<CirculationComponent>().Oxygen < oxygen - 0.15f, $"share {breath.Share:0.00}, oxygen {player.Get<CirculationComponent>().Oxygen:0.00}");
        // A roll that succeeds, and up for air.
        player.Set(new SkillsComponent { Skills = new() { ["Swimming"] = 100 } });
        checks.Roll(player);
        Input.InjectKey(Key.W, true);
        player.Get<AimComponent>().Pitch = 1.2f;
        Play(5);
        Input.InjectKey(Key.W, false);
        Play(3);
        breath = player.Get<BreathingComponent>();
        Report.Check("breathes", !player.Get<SwimmingComponent>().Sinking && breath is { Holding: false, Share: > 0.9f, Held: > 0.4f }, $"{-Sea().Over:0.00} m deep, share {breath.Share:0.00}, {breath.Held:0.00} in its lungs");

        Report.Check("breath-heard", under > 0.9f && bubbles > 3 && Times("Gasp") > gasps, $"ear {under:0.00} under, bubbles {bubbles}, gasps {gasps} then {Times("Gasp")}");

        var shore = Find(0.8, 0.9);
        Put(shore, shape.Underfoot(shore) + 0.05);
        for (int i = 0; i < 3; i++) yield return null;
        Play(1);
        Report.Check("stands", player.Get<CombatMovementComponent>().Grounded && Mode() != MovementMode.Swim, $"{Mode()}, {-Sea().Over:0.00} m deep");
        Input.InjectKey(Key.W, true);
        Play(2);
        Input.InjectKey(Key.W, false);
        var (quiet, loud) = (float.MaxValue, 0f);
        int broke = surf.Shores.Values.Sum(s => s.Broke);
        Play(12, () => { foreach (var s in surf.Shores.Values.Take(1)) (quiet, loud) = (MathF.Min(quiet, s.Level), MathF.Max(loud, s.Level)); });
        double nearest = surf.Shores.Count == 0 ? double.MaxValue : surf.Shores.Values.Min(s => s.Far);
        var feet = player.Get<TransformComponent>().Position;
        var wade = ScenarioApp.Sys<WaterSoundSystem>();
        Report.Check("wades", wade.StepAt(feet) is { Id: "StepWater" } && wade.StepAt(feet + (Sea().Up * 5f).ToDouble()) == null, $"{-Sea().Over:0.00} m deep");
        Report.Check("surf", nearest < 60 && loud > quiet * 1.3f && surf.Shores.Values.Sum(s => s.Broke) > broke, $"{surf.Shores.Count} shores, the nearest {nearest:0} m away, {quiet:0.00} to {loud:0.00} loud, {surf.Shores.Values.Sum(s => s.Broke) - broke} waves broke");
        sp.Leave();
    }
}
