using Asswipe.Shared.Physics;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Movement;
using Asswipe.Systems.Physics;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Opens a wormhole between the open ends of two arenas in different spaces and sends a player, a falling body, a shot and
/// something thrown through it.</summary>
[Scenario("wormhole")]
public static class WormholeScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    /// <summary>The picture in the mouth agrees with where C# says each ray ends: on something in the other space, or in its black sky.</summary>
    static IEnumerable LookThrough(IReadOnlyList<Wormhole> through, string name, Vector3D<double> feet)
    {
        var holes = Sys<WormholeSystem>();
        var pass = Sys<WormholePass>();
        float bend = holes.Rules.Bend;
        holes.Rules.Bend = 0f; // rays in C# only follow the flat rule
        for (int i = 0; i < 3; i++) yield return null;
        var picture = SkyScenarios.Take();
        var eye = RenderFrameContext.CameraPosition.ToDouble();
        float high = MathF.Tan(RenderFrameContext.CameraFovY / 2f), wide = high * RenderFrameContext.CameraAspect;
        int looked = 0, right = 0, things = 0;
        for (int y = 4; y < picture.Height; y += 6)
            for (int x = 4; x < picture.Width; x += 6)
            {
                float u = (x + 0.5f) / picture.Width * 2f - 1f, v = 1f - (y + 0.5f) / picture.Height * 2f;
                var way = Vector3.Normalize(RenderFrameContext.CameraForward + RenderFrameContext.CameraRight * u * wide + RenderFrameContext.CameraUp * v * high);
                var line = Wormhole.Along(through, eye, way, 300f, 1);
                // These lines end at the throat's floor, which light doesn't.
                // Nor do they know of the player, who stands before the camera.
                double along = Vector3D.Dot(feet + new Vector3D<double>(0, 0.9, 0) - eye, way.ToDouble());
                var by = eye + way.ToDouble() * along - feet;
                if (along > 0.0 && by.Y is > -0.2 and < 2.0 && Math.Sqrt(by.X * by.X + by.Z * by.Z) < 0.7) continue;
                bool inThroat = WormholeThroat.Around(through, eye) != null;
                if (line.Count < (inThroat ? 2 : 3) || !inThroat && ScenarioApp.C.WorldQuery.RaycastWorld(eye.ToFloat(), way, line[0].Length, out var _)) continue;
                bool hits = ScenarioApp.C.WorldQuery.RaycastWorld(line[^1].Origin.ToFloat(), line[^1].Direction, line[^1].Length, out var _);
                looked++;
                if (hits) things++;
                if (hits == picture.Light(x, y) > 0.004f) right++;
            }
        holes.Rules.Bend = bend;
        Report.Check(name, pass.FramesShown > 0 && looked > 50 && things > looked / 5 && things < looked && right > looked * 0.85f, $"{right} of {looked} rays end as the picture shows, {things} of them on something, {pass.Sight?.Size} pixels to a view");
    }

    /// <summary>How far light gets turned more than on a straight line, on its way between two distances (radius / distance, the further one first).
    /// As Extra in wormhole_view.frag, in small steps.</summary>
    static double Extra(double past, double from, double to, double fall)
    {
        const int steps = 4000;
        double a = Math.Asin(Math.Min(past * from, 1)), b = Math.Asin(Math.Min(past * to, 1)), sum = 0;
        for (int i = 0; i < steps; i++) sum += 1 / Math.Sqrt(1 - Math.Pow(Math.Sin(a + (b - a) * (i + 0.5) / steps) / past, fall)) - 1;
        return sum * (b - a) / steps;
    }

    /// <summary>Around the mouth, the picture shows what a picture without the mouth's bending shows where the bent light comes from.</summary>
    static IEnumerable LookPast(Wormhole hole, Vector3D<double> feet)
    {
        var rules = Sys<WormholeSystem>().Rules;
        float bend = rules.Bend;
        rules.Bend = 0f;
        for (int i = 0; i < 3; i++) yield return null;
        var straight = SkyScenarios.Take();
        rules.Bend = bend;
        for (int i = 0; i < 3; i++) yield return null;
        var picture = SkyScenarios.Take();
        var world = ScenarioApp.C.WorldQuery;
        var eye = RenderFrameContext.CameraPosition;
        float high = MathF.Tan(RenderFrameContext.CameraFovY / 2f), wide = high * RenderFrameContext.CameraAspect;
        int looked = 0, right = 0, moved = 0;
        for (int y = 4; y < picture.Height; y += 9)
            for (int x = 4; x < picture.Width; x += 9)
            {
                float u = (x + 0.5f) / picture.Width * 2f - 1f, v = 1f - (y + 0.5f) / picture.Height * 2f;
                var way = Vector3.Normalize(RenderFrameContext.CameraForward + RenderFrameContext.CameraRight * u * wide + RenderFrameContext.CameraUp * v * high);
                var middle = hole.Near.Center.ToFloat() - eye;
                float toward = Vector3.Dot(middle, way), past = (middle - way * toward).Length() / (float)hole.Radius;
                if (toward <= 0f || past is < 1.03f or > 2f || world.RaycastWorld(eye, way, toward, out var _)) continue;
                double before = Extra(past, hole.Radius / middle.Length(), 1 / past, rules.LensFall), after = Extra(past, 0, 1 / past, rules.LensFall), gone = 1e9;
                // What stands close behind the mouth is bent less.
                double behind = world.RaycastWorld(eye, way, 300f, out var straightOn) ? Math.Min((straightOn.Distance - toward) / (hole.Radius * rules.LensBehind), 1) : 1, much = behind * behind * (3 - 2 * behind);
                (before, after) = (before * much, after * much);
                var axis = Vector3.Normalize(Vector3.Cross(way, middle));
                bool under = false;
                Vector3 seen = way;
                for (int i = 0; i < 2; i++)
                {
                    var turn = Quaternion.CreateFromAxisAngle(axis, (float)(before + after * gone / (gone + past * hole.Radius)));
                    var from = eye + middle + Vector3.Transform(way * toward - middle, turn);
                    under |= from.Y < 0.05f;
                    bool hits = world.RaycastWorld(from, Vector3.Transform(way, turn), 300f, out var hit);
                    gone = hits ? hit.Distance : 1e9;
                    seen = from + Vector3.Transform(way, turn) * (float)gone - eye;
                    // Not at the player, whom these lines don't know of.
                    var goes = Vector3.Transform(way, turn);
                    float along = Vector3.Dot(feet.ToFloat() + Vector3.UnitY * 0.9f - from, goes);
                    var by = from + goes * along - feet.ToFloat();
                    under |= along > 0f && by.Y is > -0.4f and < 2.2f && by.X * by.X + by.Z * by.Z < 0.8f;
                }
                float deep = Vector3.Dot(seen, RenderFrameContext.CameraForward);
                if (under || deep <= 0f) continue;
                // Where that is in the straight picture. Its own mouth hides some of it.
                float across = Vector3.Dot(seen, RenderFrameContext.CameraRight) / deep / wide, up = Vector3.Dot(seen, RenderFrameContext.CameraUp) / deep / high;
                var goal = Vector3.Normalize(seen);
                float beside = Vector3.Dot(middle, goal);
                if (Math.Abs(across) > 0.88f || Math.Abs(up) > 0.88f || (middle - goal * beside).Length() < hole.Radius * 1.05 && beside > 0f) continue;
                looked++;
                float light = picture.Light(x, y);
                int goalX = (int)((across + 1f) / 2f * picture.Width), goalY = (int)((1f - up) / 2f * picture.Height);
                bool Near(float a, float b) => Math.Abs(a - b) < 0.03f + 0.25f * Math.Max(a, b);
                // Give or take a few pixels: edges, and what is out of focus.
                bool same = false;
                for (int i = -1; i <= 1; i++) for (int j = -1; j <= 1; j++) same |= Near(light, straight.Light(goalX + i * 5, goalY + j * 5));
                if (same) right++;
                if (!Near(light, straight.Light(x, y))) moved++;
            }
        Report.Check("bent", looked > 100 && moved > looked / 4 && right > looked * 0.78f, $"{right} of {looked} rays that pass the mouth end as the picture shows, {moved} of them show something else than without it");
    }

    /// <summary>Looking to the side in the throat, light has gone all the way around and shows the player from behind.</summary>
    static IEnumerable LookAround(Entity player, Vector3 aside)
    {
        var rules = Sys<WormholeSystem>().Rules;
        ref var body = ref player.Get<CombatMovementComponent>();
        float yaw = body.Yaw;
        void Face(float to)
        {
            player.Get<CombatMovementComponent>().Yaw = to;
            if (player.Has<AimComponent>()) player.Get<AimComponent>().Yaw = to;
        }
        Face(CombatMovementSystem.YawOf(Vector3.UnitY, aside));
        for (int i = 0; i < 12; i++) yield return null;
        var (dim, bright) = (SkyScenarios.Take(), rules.ThroatAmbient);
        rules.ThroatAmbient *= 40f; // only on people who are seen by way of the throat
        for (int i = 0; i < 3; i++) yield return null;
        var lit = SkyScenarios.Take();
        rules.ThroatAmbient = bright;
        int brighter = 0, all = 0;
        for (int y = 4; y < lit.Height; y += 9)
            for (int x = 4; x < lit.Width; x += 9, all++)
                if (lit.Light(x, y) > dim.Light(x, y) * 1.5f + 0.01f) brighter++;
        Report.Check("around", brighter > all / 200, $"the player is seen from behind in {brighter} of {all} places, looking {RenderFrameContext.CameraForward}");
        Face(yaw);
        for (int i = 0; i < 12; i++) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        var spaces = Sys<SpaceSystem>();
        var holes = Sys<WormholeSystem>();
        holes.Rules.Detail = 0.12f; // the test has no graphics card
        bool playing = sp.PlayOnGround("Arena");
        foreach (var _ in Wait(0.5f)) yield return null;
        var player = sp.PlayerEntity;
        int slot = spaces.OpenOnGround("Arena", out string error);
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("load", playing && player.IsAlive() && slot > 0, $"{sp.LastError} {error}");
        if (!player.IsAlive() || slot <= 0) yield break;
        var others = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<CombatMovementComponent>(), (Entity e) => { if (e != player) others.Add(e); });
        foreach (var e in others) if (e.IsAlive()) sp.DespawnEntity(e);
        var middle = spaces.Map.Middle(slot);
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        Vector3D<double> At() => player.Get<TransformComponent>().Position;

        // Two machines with a part each. Only with power on both is there a mouth behind each of them.
        Entity Machine(Vector3D<double> mouth, Quaternion facing)
        {
            var made = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("MachineShell");
            ref var at = ref made.Get<TransformComponent>();
            (at.Position, at.Rotation) = (mouth + Vector3.Transform(new Vector3(0, 0, 4.5f), facing).ToDouble(), facing);
            at.WorldMatrix = at.LocalMatrix;
            made.Get<MachineShellComponent>().Fittings.Add(new MachineFitting { At = new Vector2(0, 0.8f), State = FittingState.Fixed, Item = "WormholePartBlue" });
            made.Add(new MachineIndicatorStateComponent { Levels = [0f] });
            return made;
        }
        var here = Machine(new Vector3D<double>(28, 0, -4), Quaternion.Identity);
        var there = Machine(middle + new Vector3D<double>(28, 0, -4), turned);
        here.Get<MachineIndicatorStateComponent>().Levels[0] = 1.2f;
        foreach (var _ in Wait(0.5f)) yield return null;
        int half = holes.Open.Count;
        there.Get<MachineIndicatorStateComponent>().Levels[0] = 1.2f;
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("open", half == 0 && holes.Open.Count == 2 && here.Has<WormholeMouthComponent>() && there.Has<WormholeMouthComponent>(), $"{half} open with power on one, {holes.Open.Count} (counted from both sides) with power on both");
        if (holes.Open.Count != 2) yield break;
        var hole = holes.Open.First(h => spaces.SlotAt(h.Near.Center) == 0);

        // The throat keeps people on its floor, also between two places where nothing pulls.
        void Strength(float g) => ScenarioApp.C.World.Query(new QueryDescription().WithAll<GravityBoxComponent, MapEntityComponent>(), (ref GravityBoxComponent box) => box.Strength = g);
        Strength(0f);
        for (int i = 0; i < 3; i++) yield return null;
        var pull = Sys<GravitySystem>();
        var (freely, home) = (pull.At(hole.Near.Center), At());
        var middleOfIt = WormholeThroat.PointAt(hole, new ThroatPlace(0.0, 0.0, hole.Length / 2));
        spaces.Cross(player, middleOfIt + new Vector3D<double>(0, 0.5, 0), Quaternion.Identity);
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) yield return null;
        Report.Check("pull", freely == Vector3.Zero && player.Get<CombatMovementComponent>().Grounded && (At() - middleOfIt).Length < 0.5,
            $"{freely} g at the mouth, {pull.At(At())} in the throat, where they are {(At() - middleOfIt).Length:0.00} m from where they were put, {player.Get<CombatMovementComponent>().Mode}");
        Strength(1f);
        spaces.Cross(player, home, Quaternion.Identity);
        for (int i = 0; i < 3; i++) yield return null;

        // The machine stands in front of its mouth, so walk in from beside it.
        spaces.Cross(player, new Vector3D<double>(35, 0, -4), turned); // facing it, from where the camera is still its usual distance away
        foreach (var _ in Wait(1f)) yield return null;
        holes.Rules.Detail = 0.5f; // the way through is small from here
        foreach (var _ in LookThrough([hole], "seen", At())) yield return null;
        foreach (var _ in LookPast(hole, At())) yield return null;
        holes.Rules.Detail = 0.12f;
        var from = At();
        double jump = 0, height = 0;
        int through = 0;
        float within = 0f;
        float lean = 1f, camera = 0f, zoom = 0f;
        bool looked = false;
        for (float t = 0; t < 6f && through < 30; t += ScenarioApp.LastDelta)
        {
            // On toward the other side, whichever way that is here.
            bool throat = holes.ThroatAt(At()) != null;
            if (through == 0) player.Get<CombatMovementComponent>().Velocity = throat ? Vector3.UnitZ * (hole.Flipped ? 4f : -4f) : -Vector3.UnitX * 4f;
            if (throat)
            {
                within += ScenarioApp.LastDelta;
                if (within > 0.45f && !looked)
                {
                    looked = true;
                    player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
                    foreach (var _ in LookThrough(holes.Open, "inside", At())) yield return null;
                    foreach (var _ in LookAround(player, Vector3.UnitX)) yield return null;
                    continue;
                }
            }
            var before = At();
            float CameraAway() => (float)(RenderFrameContext.Eye - At()).Length;
            float wasAway = CameraAway();
            yield return null;
            // The camera comes closer and goes back no faster than the player moves, and doesn't jump where they cross.
            zoom = MathF.Max(zoom, MathF.Abs(CameraAway() - wasAway));
            // Into the throat and out of it, nobody lands anywhere else than where they were going.
            if (spaces.SlotOf(player) != spaces.SlotAt(before)) jump = Math.Max(jump, (holes.SameSide(before, At()) - At()).Length);
            if (spaces.SlotOf(player) == slot) through++;
            height = Math.Max(height, Math.Abs(At().Y));
            lean = MathF.Min(lean, CombatMovementSystem.UpOf(player).Y);
            if (within > 0f) camera = MathF.Max(camera, (float)(RenderFrameContext.CameraPosition.ToDouble() - At()).Length);
        }
        foreach (var _ in Wait(0.5f)) yield return null;
        var after = At() - middle;
        Report.Check("walk", through > 0 && within > 0.7f && jump < 0.4 && height < 0.05 && lean > 0.99f && after.X < 25.2 && player.Get<CombatMovementComponent>().Grounded && player.Get<RagdollComponent>().Mode == RagdollMode.Animated,
            $"in from {from}, out at {after}; {jump:0.00} m at most in a step across, {within:0.00} s in the throat, at most {height:0.000} m off the floor, up.Y at least {lean:0.000}, {player.Get<RagdollComponent>().Mode}");
        double inside = holes.Open.Min(h => (RenderFrameContext.CameraPosition.ToDouble() - h.Near.Center).Length - h.Radius);
        Report.Check("camera", camera < 6f && inside > 0 && zoom < 0.6f, $"at most {camera:0.0} m from the player, {inside:0.00} m off the mouth, {zoom:0.00} m closer or further at most in a frame");

        // Back again, falling: the whole body goes, and keeps falling.
        spaces.Cross(player, middle + new Vector3D<double>(22.8, 0, -4), Quaternion.Identity);
        foreach (var _ in Wait(0.5f)) yield return null;
        // Physics only starts 10 s after the game does.
        foreach (var _ in Wait(6f)) yield return null;
        bool falling = Sys<FallSystem>().StartFlail(player, new Vector3(7, 3, 0));
        for (float t = 0; t < 2f && spaces.SlotOf(player) == slot; t += ScenarioApp.LastDelta) yield return null;
        for (int i = 0; i < 3; i++) yield return null;
        int lost = 0, parts = 0;
        var ragdolls = Sys<RagdollSystem>();
        var physics = Sys<BepuPhysicsSystem>();
        if (ragdolls.Instances.TryGetValue(player, out var rig))
            foreach (var part in rig.Slots) if (part.Exists) { parts++; if ((physics.GetPose(part.Body.Handle).Position - At()).Length > 2.5) lost++; }
        var mode = player.Get<RagdollComponent>().Mode;
        for (float t = 0; t < 5f && (holes.ThroatAt(At()) != null || t < 1.5f || Math.Abs(At().Y) > 0.6); t += ScenarioApp.LastDelta) yield return null;
        Report.Check("fall", falling && spaces.SlotOf(player) != slot && parts > 5 && lost == 0 && mode == RagdollMode.Active && Math.Abs(At().Y) < 0.6, $"at {At()} in space {spaces.SlotOf(player)}, {mode}, {lost} of {parts} parts left behind");
        spaces.Cross(player, new Vector3D<double>(33, 0, -4), Quaternion.Identity);

        // A shot at someone on the other side, along the line that light would take from them.
        var dummy = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("SwordDummy");
        spaces.Cross(dummy, middle + new Vector3D<double>(22, 0, -4), Quaternion.Identity);
        foreach (var _ in Wait(1f)) yield return null;
        var damage = Sys<DamageSystem>();
        damage.TryGetColliderPose(dummy, "chest", out var chest, out var collider);
        var target = chest.Center;
        var way = Vector3.Normalize((middle + new Vector3D<double>(28, 0.3, -4) - target).ToFloat());
        var line = holes.Along(target, way, 12f);
        var last = line[^1];
        var muzzle = last.Origin + (last.Direction * last.Length).ToDouble();
        int hits = Sys<FirearmEffectsSystem>().LocalHits;
        var shot = new FirearmTriggerEvent(player, TriggerResult.Fired, muzzle, -last.Direction, "Pistol9mm", 1);
        sp.RaiseLocalEvent(ref shot);
        Report.Check("shot", line.Count == 3 && spaces.SlotAt(muzzle) == 0 && collider != null && Sys<FirearmEffectsSystem>().LocalHits == hits + 1, $"{line.Count} pieces, from {muzzle} in space {spaces.SlotAt(muzzle)}: {Sys<FirearmEffectsSystem>().LocalHits - hits} hits");

        var throws = Sys<ThrowSystem>();
        throws.Projectiles.Add(new ThrownProjectile { Thrower = player, Position = muzzle, Velocity = -last.Direction * 60f });
        for (float t = 0; t < 2f && throws.Projectiles.Count > 0; t += ScenarioApp.LastDelta) yield return null;
        var landed = throws.Landed.LastOrDefault();
        Report.Check("throw", landed?.Hit?.Hit.Target == dummy, landed == null ? "never landed" : $"landed at {landed.Position - middle}");

        // Without power both mouths close, and nobody stays in between.
        dummy.Get<TransformComponent>().Position = hole.Throat;
        yield return null;
        yield return null;
        bool was = holes.ThroatAt(dummy.Get<TransformComponent>().Position) != null;
        here.Get<MachineIndicatorStateComponent>().Levels[0] = 0f;
        for (int i = 0; i < 4; i++) yield return null;
        Report.Check("close", holes.Open.Count == 0 && !there.Has<WormholeMouthComponent>(), $"{holes.Open.Count} open");
        var left = dummy.Get<TransformComponent>().Position;
        double off = Math.Min((left - hole.Near.Center).Length, (left - hole.Far.Center).Length) - hole.Radius;
        Report.Check("out", was && off is > 0 and < 1.5 && spaces.SlotAt(hole.Throat) is var gone && (gone == 0 || gone == slot), $"was in it {was}, then {off:0.00} m from a mouth");
        sp.Leave();
    }
}
