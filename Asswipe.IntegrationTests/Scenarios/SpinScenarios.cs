using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Systems.Gravity;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Runs, jumps and turns on a gravity machine on the inside of a spinning ring.</summary>
public static class SpinScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Ring");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player.IsAlive() && player.Has<CombatMovementComponent>(), sp.LastError ?? "");
        if (!player.IsAlive()) yield break;

        Vector3 Feet() => player.Get<TransformComponent>().Position.ToFloat();
        Vector3 Up() => Vector3.Transform(Vector3.UnitY, player.Get<TransformComponent>().Rotation);
        Vector3 In() => -Vector3.Normalize(Feet() with { Y = 0f });
        float Around() => MathF.Atan2(Feet().X, Feet().Z) * 100f; // metres along the floor
        bool Stands() => player.Get<CombatMovementComponent>().Grounded && Vector3.Dot(Up(), In()) > 0.995f && MathF.Abs((Feet() with { Y = 0f }).Length() - 100f) < 0.4f;
        string How() => $"at {Feet()}, up {Up()}, {player.Get<CombatMovementComponent>().Mode}, {player.Get<CombatMovementComponent>().Weight:0.00} g";
        Report.Check("stand", Stands() && player.Get<CombatMovementComponent>().Weight is > 0.95f and < 1.05f, How());

        // With the spin, and back against it.
        float[] weight = new float[2], went = new float[2];
        bool stood = true;
        for (int way = 0; way < 2; way++)
        {
            float from = Around();
            for (float t = 0; t < 3f; t += ScenarioApp.LastDelta)
            {
                player.Get<CombatMovementComponent>().Velocity = Vector3.Cross(Vector3.UnitY, -In()) * (way == 0 ? 5f : -5f);
                yield return null;
                weight[way] = player.Get<CombatMovementComponent>().Weight;
                stood &= Stands();
            }
            went[way] = Around() - from;
        }
        Report.Check("run", stood && went[0] > 10f && went[1] < -10f && weight[0] is > 1.25f and < 1.4f && weight[1] is > 0.6f and < 0.75f,
            $"{went[0]:0.0} m at {weight[0]:0.00} g, {went[1]:0.0} m at {weight[1]:0.00} g; {How()}");

        foreach (var _ in Wait(1f)) yield return null;
        float before = Around(), high = 0f;
        player.Get<CombatMovementComponent>().Velocity = In() * 5.2f;
        player.Get<CombatMovementComponent>().Grounded = false;
        player.Get<CombatMovementComponent>().Mode = MovementMode.Airborne;
        for (float t = 0; t < 2f && (t < 0.2f || !player.Get<CombatMovementComponent>().Grounded); t += ScenarioApp.LastDelta)
        {
            yield return null;
            high = MathF.Max(high, 100f - (Feet() with { Y = 0f }).Length());
        }
        float drifted = Around() - before;
        Report.Check("jump", high is > 0.5f and < 1f && MathF.Abs(drifted) is > 0.08f and < 0.35f && Stands(), $"{high:0.00} m high, came down {drifted:0.00} m along the ring; {How()}");

        // The sun stands still out there, and the ring makes 3 turns a minute.
        Vector3 Sun()
        {
            Vector3 way = default;
            ScenarioApp.C.World.Query(new QueryDescription().WithAll<LightComponent, TransformComponent>(), (ref LightComponent l, ref TransformComponent t) =>
            {
                if (l.LightType == LightType.Directional) way = Vector3.Transform(-Vector3.UnitZ, t.Rotation);
            });
            return way;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Vector3 sun = Sun();
        foreach (var _ in Wait(1f)) yield return null;
        float expected = (float)clock.Elapsed.TotalSeconds * 18f;
        Vector3 later = Sun(), a = sun with { Y = 0f }, b = later with { Y = 0f };
        float turned = MathF.Atan2(Vector3.Cross(a, b).Y, Vector3.Dot(a, b)) * 180f / MathF.PI;
        float off = MathF.Abs(MathF.IEEERemainder(turned + expected, 360f));
        Report.Check("sky", off < 6f && MathF.Abs(sun.Y - later.Y) < 0.01f, $"the sun went {turned:0} degrees round in the time for {-expected:0}");

        // The console's lever, all the way and back.
        Entity console = Entity.Null, lever = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (Entity e, ref MachineControlComponent c) => { if (c.Id == "pull") (lever, console) = (e, c.Machine); });
        if (console == Entity.Null) { Report.Check("machine", false, "no console"); yield break; }
        var gravity = ScenarioApp.Sys<GravitySystem>();
        var place = console.Get<TransformComponent>();
        var over = place.Position + Vector3.Transform(Vector3.UnitY * 1.5f, place.Rotation).ToDouble();
        bool none = !console.Has<GravityBoxComponent>() && gravity.DriftAt(over, Vector3.UnitX * 5f) != Vector3.Zero;
        void Lever(float degrees) { lever.Get<MachineControlComponent>().Value = degrees; }
        for (float t = 0; t < 0.6f; t += ScenarioApp.LastDelta) { Lever(50f); yield return null; }
        Vector3 pull = gravity.At(over);
        Report.Check("machine", none && MathF.Abs(pull.Length() - 1f) < 0.05f && Vector3.Dot(Vector3.Normalize(pull), Vector3.Transform(-Vector3.UnitY, place.Rotation)) > 0.999f
            && gravity.DriftAt(over, Vector3.UnitX * 5f) == Vector3.Zero, $"pulls {pull} there");
        for (float t = 0; t < 0.6f; t += ScenarioApp.LastDelta) { Lever(0f); yield return null; }
        Report.Check("machine.off", !console.Has<GravityBoxComponent>() && !console.Has<GravityMachineComponent>(), $"pulls {gravity.At(over)} there");
        sp.Leave();
    }
}
