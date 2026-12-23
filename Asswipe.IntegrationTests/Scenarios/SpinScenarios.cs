using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Systems.Gravity;
using Silk.NET.Maths;
using Vector3 = System.Numerics.Vector3;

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

        // The walk cycle goes by the floor's up and the way walked, whichever way round the ring that is.
        var bones = SkeletonHierarchy.BoneMap(player);
        Vector3D<double> Ankle() => SkeletonHierarchy.ComputeWorldMatrix(bones["foot.L"]).GetTranslation();
        Vector3 InBody() => Vector3.Transform((Ankle() - player.Get<TransformComponent>().Position).ToFloat(), Quaternion.Inverse(player.Get<TransformComponent>().Rotation));
        foreach (var _ in Wait(1f)) yield return null;
        float rest = InBody().Y;
        bool strides = true;
        string steps = "";
        foreach (var (name, spin, axis) in new[] { ("with the spin", 1f, 0f), ("against it", -1f, 0f), ("across it", 0f, 1f), ("back across", 0f, -1f) })
        {
            Vector3 low = new(float.MaxValue), top = new(float.MinValue);
            float slid = 0f, walked = 0f;
            (Vector3D<double> Foot, Vector3D<double> Body)? planted = null;
            for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta)
            {
                player.Get<CombatMovementComponent>().Velocity = (Vector3.Cross(Vector3.UnitY, -In()) * spin + Vector3.UnitY * axis) * 1.6f;
                yield return null;
                if (t < 1.2f) continue; // turning round
                Vector3 foot = InBody();
                low = Vector3.Min(low, foot);
                top = Vector3.Max(top, foot);
                // While it is down, the foot stays where it is and the body passes over it.
                (Vector3D<double> Foot, Vector3D<double> Body) now = (Ankle(), player.Get<TransformComponent>().Position);
                bool down = foot.Y < rest + 0.01f;
                if (down && planted is { } was) { slid += (float)(now.Foot - was.Foot).Length; walked += (float)(now.Body - was.Body).Length; }
                planted = down ? now : null;
            }
            Vector3 range = top - low; // x to the side, y up, z forward
            strides &= range.Z > 0.3f && range.X < 0.05f && range.Y is > 0.04f and < 0.3f && MathF.Abs(low.Y - rest) < 0.03f && slid < 0.3f * walked;
            steps += $"{name}: {range.Z:0.00} m fore and aft, {range.X:0.00} m sideways, {range.Y:0.00} m up, slid {slid:0.00} of {walked:0.00} m; ";
            foreach (var _ in Wait(0.5f)) yield return null;
        }
        Report.Check("gait", strides, steps);

        // Walking costs the same oxygen along the floor whichever way it goes, the spin's own axis included.
        var limbs = ScenarioApp.Sys<LimbConditionSystem>();
        float Draw(Vector3 velocity)
        {
            player.Get<CombatMovementComponent>().Velocity = velocity;
            player.Get<CirculationComponent>().LimbDraw = 0f;
            limbs.Update(1f / 60f);
            return player.Get<CirculationComponent>().LimbDraw;
        }
        float still = Draw(Vector3.Zero), along = Draw(Vector3.Cross(Vector3.UnitY, -In()) * 1.6f), athwart = Draw(Vector3.UnitY * 1.6f);
        player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        Report.Check("stamina", along > still && MathF.Abs(athwart - along) < 0.01f * along, $"draws {still:0.00000} still, {along:0.00000} along the ring, {athwart:0.00000} across it");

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
