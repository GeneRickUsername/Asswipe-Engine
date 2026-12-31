using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Alt-clicks a console from behind it, walks round to its front, and works it with both hands.</summary>
[Scenario("machine-stand", Small = true)]
public static class MachineStandScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    static Vector3D<double> HandAt(Entity player, Entity hand)
    {
        HolsterSystem.TryHandSocket(player, hand.Get<BoneComponent>().BoneName, out var at, out _);
        return at;
    }

    /// <summary>Where on the screen a point is seen.</summary>
    internal static Vector2 Pixel(Vector3D<double> point)
    {
        var size = Input.FramebufferSize;
        Vector2 best = default;
        float least = float.MaxValue;
        for (int x = 0; x < 192; x++)
            for (int y = 0; y < 108; y++)
            {
                var at = new Vector2((x + 0.5f) / 192f * size.X, (y + 0.5f) / 108f * size.Y);
                Input.InjectCursor(at);
                if (!EditorViewport.TryMouseRay(out var eye, out var dir)) continue;
                var to = (point - eye).ToFloat();
                float miss = Vector3.Dot(to, dir) > 0f ? Vector3.Cross(dir, to).Length() : float.MaxValue;
                if (miss < least) (least, best) = (miss, at);
            }
        return best;
    }

    /// <summary>A real click on a point: with Alt held and looking to a machine, or as it is.</summary>
    internal static IEnumerable ClickOn(Entity player, Func<Vector3D<double>> target, Entity faced)
    {
        if (faced != Entity.Null)
        {
            var to = faced.Get<TransformComponent>().Position - player.Get<TransformComponent>().Position;
            player.Get<AimComponent>().Yaw = CombatMovementSystem.YawOf(Vector3.UnitY, to.ToFloat());
            player.Get<AimComponent>().Pitch = 0f;
            Input.InjectKey(Key.AltLeft, true);
        }
        foreach (var _ in Wait(0.3f)) yield return null;
        Input.InjectCursor(Pixel(target()));
        Input.InjectMouseButton(MouseButton.Left, true);
        yield return null;
        yield return null;
        Input.InjectMouseButton(MouseButton.Left, false);
        Input.InjectKey(Key.AltLeft, false);
        yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player != Entity.Null, sp.LastError ?? "");
        if (player == Entity.Null) yield break;

        // The console's back is to the player.
        var console = C.PrototypeManager.SpawnFromPrototype("MachineConsole");
        ref var place = ref console.Get<TransformComponent>();
        place.Position = player.Get<TransformComponent>().Position + new Vector3D<double>(0, 0, 2.2);
        foreach (var _ in Wait(0.5f)) yield return null;

        // A real Alt-click: the pointer over the panel, Alt down, the left button pressed.
        var clicks = Sys<AltClickSystem>();
        Func<Vector3D<double>> controls = () => MachineInteraction.PickPoint(console.Get<TransformComponent>(), console.Get<MachineComponent>());
        IEnumerable Click(Func<Vector3D<double>>? target = null, bool alt = true) => ClickOn(player, target ?? controls, alt ? console : Entity.Null);

        // ------------------------------------------------------------------ setting off, and changing one's mind
        foreach (var _ in Click()) yield return null;
        string said = clicks.Last;
        foreach (var _ in Wait(0.3f)) yield return null;
        bool going = player.Has<MachineApproachComponent>();
        Input.InjectKey(Key.S, true);
        foreach (var _ in Wait(0.2f)) yield return null;
        bool off = !player.Has<MachineApproachComponent>() && !player.Has<MachineOperatorComponent>();
        Input.InjectKey(Key.S, false);
        Report.Check("walk.sets-off", going, said);
        Report.Check("walk.called-off", going && off, $"going {going}, off {off}");

        // ------------------------------------------------------------------ round to the front
        foreach (var _ in Click()) yield return null;
        float took = 0f;
        var way = new System.Text.StringBuilder();
        float told = 0f;
        for (; took < 12f && !player.Has<MachineOperatorComponent>() && player.Has<MachineApproachComponent>(); took += LastDelta)
        {
            if (took >= told)
            {
                var p = player.Get<TransformComponent>().Position - console.Get<TransformComponent>().Position;
                way.Append($" {p.X:0.0},{p.Z:0.0}");
                told += 0.25f;
            }
            yield return null;
        }
        foreach (var _ in Wait(1f)) yield return null;
        var (spot, front) = MachineStand.Spot(C.World, console);
        var miss = player.Get<TransformComponent>().Position - spot;
        double far = new Vector2D<double>(miss.X, miss.Z).Length;
        bool there = player.Has<MachineOperatorComponent>();
        Report.Check("walk.arrives", there && far < 0.25, $"operating {there}, {far:0.00} m from its place after {took:0.0} s, by{way}");
        float facing = Vector3.Dot(CombatMovementSystem.Forward(Vector3.UnitY, player.Get<CombatMovementComponent>().Yaw), -front);
        Report.Check("walk.faces", there && facing > 0.99f, $"facing {facing:0.000}");
        if (!there) yield break;

        // ------------------------------------------------------------------ either hand gets to the outermost controls
        var outer = new List<(float X, Entity Control)>();
        C.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (Entity e, ref MachineControlComponent c) => { if (c.Machine == console) outer.Add((c.Pivot.X, e)); });
        outer.Sort((a, b) => a.X.CompareTo(b.X));
        var gaps = new List<string>();
        bool reached = true;
        for (int hand = 0; hand < 2; hand++)
        {
            foreach (var want in new[] { outer[0].Control, outer[^1].Control })
            {
                var (place1, info1) = (console.Get<TransformComponent>(), console.Get<MachineComponent>());
                var c1 = want.Get<MachineControlComponent>();
                var grip1 = MachineControlGeometry.LocalHandle(in c1, c1.Value);
                var on = MachineCursor.PanelPoint(in place1, in info1, grip1);
                for (int i = 0; i < 60 && player.Get<MachineOperatorComponent>().Hover != want; i++)
                {
                    player.Get<MachineOperatorComponent>().Cursor = on + new Vector2((i % 10 - 5) * 0.03f, (i / 10 - 3) * 0.04f);
                    yield return null;
                }
                bool over = player.Get<MachineOperatorComponent>().Hover == want;
                foreach (var _ in Wait(1f)) yield return null;
                double gap = (HandAt(player, HandsSystem.Active(player)) - MachineControlGeometry.ToWorld(in place1, grip1)).Length;
                reached &= over && gap < 0.12;
                gaps.Add($"{c1.Id} {(over ? "" : "not under the cursor ")}{gap:0.00} m, lean {player.Get<CombatMovementComponent>().Tilt}");
            }
            Input.InjectKey(Key.X, true);
            yield return null;
            yield return null;
            Input.InjectKey(Key.X, false);
            yield return null;
        }
        Report.Check("hands.reach", reached, string.Join("; ", gaps));

        // ------------------------------------------------------------------ pushed off its place
        player.Get<TransformComponent>().Position += new Vector3D<double>(0.45, 0, 0.3);
        yield return null;
        double pushed = Off(false);
        foreach (var _ in Wait(2f)) yield return null;
        facing = Vector3.Dot(CombatMovementSystem.Forward(Vector3.UnitY, player.Get<CombatMovementComponent>().Yaw), -front);
        Report.Check("keeps.place", pushed > 0.4 && facing > 0.99f && Off(false) < 0.25 && player.Has<MachineOperatorComponent>(), $"pushed {pushed:0.00} m off, then {Off(false):0.00} m, facing {facing:0.000}");

        // ------------------------------------------------------------------ one hand keeps the lever, the other goes to the panel
        var lever = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (Entity e, ref MachineControlComponent c) => { if (c.Machine == console && c.Kind == ControlKind.Lever) lever = e; });
        var t = console.Get<TransformComponent>();
        var m = console.Get<MachineComponent>();
        var first = HandsSystem.Active(player);
        var control = lever.Get<MachineControlComponent>();
        var handle = MachineCursor.PanelPoint(in t, in m, MachineControlGeometry.LocalHandle(in control, control.Value));
        // Sticking out, it is seen off its place on the panel: find where.
        IEnumerable OverLever()
        {
            for (int i = 0; i < 100 && player.Get<MachineOperatorComponent>().Hover != lever; i++)
            {
                player.Get<MachineOperatorComponent>().Cursor = handle * (1f + i / 10 * 0.15f) + new Vector2(0f, (i % 10 - 5) * 0.04f);
                yield return null;
            }
        }
        foreach (var _ in OverLever()) yield return null;
        Input.InjectKey(Key.J, true);
        foreach (var _ in Wait(0.7f)) yield return null;
        bool took1 = player.Get<MachineOperatorComponent>().Grab == lever;
        // Close up, nothing of the body but the arms is in view.
        List<string> InView()
        {
            var lens = player.Get<CharacterRigComponent>().Camera;
            var (eye, open) = (lens.Get<TransformComponent>(), lens.Get<CameraComponent>());
            float tan = MathF.Tan(open.FieldOfView * MathF.PI / 360f), wide = tan * Input.FramebufferSize.X / Input.FramebufferSize.Y;
            var seen = new List<string>();
            foreach (var (name, bone) in SkeletonHierarchy.BoneMap(player))
            {
                var p = Vector3.Transform((SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation() - eye.Position).ToFloat(), Quaternion.Inverse(eye.Rotation));
                if (-p.Z > open.NearClip && MathF.Abs(p.X) < -p.Z * wide && MathF.Abs(p.Y) < -p.Z * tan) seen.Add($"{name} {p.X:0.00},{p.Y:0.00},{-p.Z:0.00}");
            }
            return seen;
        }
        var inView = InView();
        var body = inView.Where(n => !new[] { "arm", "hand", "palm", "f_", "thumb" }.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        Report.Check("view.clear", body.Count == 0 && inView.Count > 0, string.Join("; ", body.Count > 0 ? body : inView));

        // Alt zooms out: the view turns with the mouse, and the hand and the body stay, without the button too. Alt again lets go.
        IEnumerable Alt()
        {
            Input.InjectKey(Key.AltLeft, true);
            foreach (var _ in Wait(0.1f)) yield return null;
            Input.InjectKey(Key.AltLeft, false);
            foreach (var _ in Wait(0.6f)) yield return null;
        }
        bool Keeps() => player.Has<MachineOperatorComponent>() && player.Get<MachineOperatorComponent>().Grab == lever && lever.Get<MachineControlComponent>().Grabbed;
        float LooksFrom() => Vector3.Dot(CombatMovementSystem.Forward(Vector3.UnitY, player.Get<AimComponent>().Yaw), -front);
        foreach (var _ in Alt()) yield return null;
        Input.InjectKey(Key.J, false);
        Sys<AimCameraSystem>().InjectedLook = new Vector2(1.2f / player.Get<CharacterRigComponent>().LookSensitivity, 0f);
        foreach (var _ in Wait(1f)) yield return null;
        float zoom = player.Get<CharacterRigComponent>().MachineBlend, looks = LooksFrom();
        facing = Vector3.Dot(CombatMovementSystem.Forward(Vector3.UnitY, player.Get<CombatMovementComponent>().Yaw), -front);
        var leverNow = lever.Get<MachineControlComponent>();
        double gripped = (HandAt(player, first) - MachineControlGeometry.ToWorld(in t, MachineControlGeometry.LocalHandle(in leverNow, leverNow.Value))).Length;
        Report.Check("hands.alt-zooms-out", took1 && Keeps() && zoom < 0.01f && looks < 0.6f && facing > 0.99f && gripped < 0.12,
            $"holds it {Keeps()}, zoom {zoom:0.00}, looks {looks:0.00}, body {facing:0.00}, the hand is {gripped:0.00} m from it");
        foreach (var _ in Alt()) yield return null;
        Report.Check("hands.alt-lets-go", !player.Has<MachineOperatorComponent>() && !lever.Get<MachineControlComponent>().Grabbed, $"at it {player.Has<MachineOperatorComponent>()}");

        // Back at it, with the lever in hand again.
        foreach (var _ in Click()) yield return null;
        for (float w = 0; w < 4f && player.Has<MachineApproachComponent>(); w += LastDelta) yield return null;
        foreach (var _ in Wait(0.8f)) yield return null;
        foreach (var _ in OverLever()) yield return null;
        Input.InjectKey(Key.J, true);
        foreach (var _ in Wait(0.7f)) yield return null;
        took1 = Keeps();
        var second = HandsSystem.All(player).First(h => h != first && HandsSystem.Valid(h));
        var before = HandAt(player, second);
        Input.InjectKey(Key.X, true);
        yield return null;
        yield return null;
        Input.InjectKey(Key.X, false);
        float along = 0f;
        for (; along < 0.2f; along += LastDelta) yield return null;
        var midway = HandAt(player, second);
        Input.InjectKey(Key.J, false);
        foreach (var _ in Wait(0.8f)) yield return null;
        var after = HandAt(player, second);
        var op = player.Get<MachineOperatorComponent>();
        var c = lever.Get<MachineControlComponent>();
        double off1 = (HandAt(player, first) - MachineControlGeometry.ToWorld(in t, MachineControlGeometry.LocalHandle(in c, c.Value))).Length;
        Report.Check("hands.holds", took1 && op.Held == lever && c.Grabbed && op.Grab == Entity.Null && HandsSystem.Active(player) == second && off1 < 0.12,
            $"took it {took1}, still held {op.Held == lever} {c.Grabbed}, the hand is {off1:0.00} m from it");
        double whole = (after - before).Length, part = (midway - before).Length;
        Report.Check("hands.blends", whole > 0.1 && part > 0.02 * whole && part < 0.95 * whole, $"{part:0.00} m of {whole:0.00} m after {along:0.00} s");

        // Back to the first hand: it has nothing pressed any more, so it lets go.
        Input.InjectKey(Key.X, true);
        yield return null;
        yield return null;
        Input.InjectKey(Key.X, false);
        foreach (var _ in Wait(0.2f)) yield return null;
        op = player.Get<MachineOperatorComponent>();
        Report.Check("hands.lets-go", op.Held == Entity.Null && op.Grab == Entity.Null && !lever.Get<MachineControlComponent>().Grabbed && HandsSystem.Active(player) == first, "");

        // ------------------------------------------------------------------ up to the board panel, tool in hand
        // A move key walks away from the machine.
        double stood = Off(false);
        foreach (var _ in Back()) yield return null;
        Report.Check("walk.leaves", !player.Has<MachineOperatorComponent>() && Off(false) > stood + 0.2, $"at it {player.Has<MachineOperatorComponent>()}, {Off(false):0.00} m from its place");
        BoardFrame Bay() => BoardBays.FrameOf(console.Get<TransformComponent>(), console.Get<BoardBayComponent>());
        double Off(bool board)
        {
            var d = player.Get<TransformComponent>().Position - MachineStand.Spot(C.World, console, board).At;
            return new Vector2D<double>(d.X, d.Z).Length;
        }
        foreach (var _ in Back()) yield return null;
        var driver = C.PrototypeManager.SpawnFromPrototype("Screwdriver");
        driver.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Vector3D<double>(0, 1, 0);
        Sys<HandReachSystem>().Grab(player, driver);
        for (float w = 0; w < 4f && HandReachSystem.Busy(player); w += LastDelta) yield return null;
        foreach (var _ in Click(() => Bay().Center)) yield return null;
        said = clicks.Last;
        for (float w = 0; w < 8f && player.Has<MachineApproachComponent>(); w += LastDelta) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        bool at = player.Has<BoardWorkerComponent>();
        facing = Vector3.Dot(CombatMovementSystem.Forward(Vector3.UnitY, player.Get<CombatMovementComponent>().Yaw), -Bay().Normal);
        Report.Check("board.arrives", at && Off(true) < 0.25 && facing > 0.99f, $"{said}; at it {at}, {Off(true):0.00} m off, facing {facing:0.000}");
        float crouch = player.Get<CombatMovementComponent>().Crouch;
        Report.Check("board.crouches", at && crouch > 0.85f, $"crouch {crouch:0.00}");
        if (!at) yield break;

        // Close up, and no part of the body but the arms between the camera and the board.
        var camera = player.Get<CharacterRigComponent>().Camera.Get<TransformComponent>().Position;
        double near = Vector3D.Dot(camera - Bay().Center, Bay().Normal.ToDouble());
        var hiding = new List<string>();
        var lines = new System.Text.StringBuilder();
        foreach (var (name, bone) in SkeletonHierarchy.BoneMap(player))
        {
            var p = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
            double depth = Vector3D.Dot(p - Bay().Center, Bay().Normal.ToDouble());
            lines.Append($" {name} {depth:0.00}/{(p - player.Get<TransformComponent>().Position).Y:0.00}");
            if (depth < near + 0.05 && !new[] { "arm", "hand", "palm", "f_", "thumb" }.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) hiding.Add(name);
        }
        Report.Info(lines.ToString());
        Report.Check("board.view", near < 0.6 && hiding.Count == 0, $"camera {near:0.00} m from the board; in front of it: {string.Join(", ", hiding)}");

        // A plain click works.
        foreach (var _ in Click(() => Bay().World(BoardBays.Screws[0], 0f), alt: false)) yield return null;
        foreach (var _ in Wait(0.2f)) yield return null;
        Report.Check("board.works", console.Get<BoardBayComponent>().ScrewsOut == 1 && player.Has<BoardWorkerComponent>(), $"screws out {console.Get<BoardBayComponent>().ScrewsOut}; {clicks.Last}");

        // The mount swings open and shut with the button held, without Alt, and Alt-clicks don't leave.
        Sys<HandsSystem>().LetGo(player, driver);
        ref var opened = ref console.Get<BoardBayComponent>();
        (opened.ScrewsOut, opened.CoverOff) = (15, true);
        yield return null;
        BoardFrame Mount() => BoardBays.MountFrame(Bay(), console.Get<BoardBayComponent>());
        IEnumerable Drag(Func<Vector3D<double>> start, float up)
        {
            var from = Pixel(start());
            var to = Pixel(start() + (Bay().Up * up).ToDouble());
            Input.InjectCursor(from);
            yield return null;
            Input.InjectMouseButton(MouseButton.Left, true);
            for (int i = 0; i <= 10; i++) { Input.InjectCursor(Vector2.Lerp(from, to, i / 10f)); yield return null; }
            Input.InjectMouseButton(MouseButton.Left, false);
            foreach (var _ in Wait(0.5f)) yield return null;
        }
        foreach (var _ in Drag(() => Mount().World(new Vector2(0.2f, BoardBays.MountTop)), -0.14f)) yield return null;
        float open = console.Get<BoardBayComponent>().Mount;
        string dragged = clicks.Last;
        foreach (var _ in Drag(() => Mount().World(new Vector2(0.1f, 0f)), 0.14f)) yield return null;
        float shut = console.Get<BoardBayComponent>().Mount;
        Report.Check("board.swings", open > 0.99f && shut < 0.01f && player.Has<BoardWorkerComponent>(), $"open {open:0.00} ({dragged}), then {shut:0.00} ({clicks.Last})");
        Input.InjectKey(Key.AltLeft, true);
        foreach (var _ in Drag(() => Mount().World(new Vector2(0.2f, BoardBays.MountTop)), -0.14f)) yield return null;
        open = console.Get<BoardBayComponent>().Mount;
        foreach (var _ in Drag(() => Bay().World(new Vector2(0f, -0.36f)), 0f)) yield return null;
        Input.InjectKey(Key.AltLeft, false);
        yield return null;
        Report.Check("board.alt-stays", open > 0.99f && clicks.Last.StartsWith("Not on") && player.Has<BoardWorkerComponent>(), $"open {open:0.00}, at it {player.Has<BoardWorkerComponent>()}; {clicks.Last}");
        foreach (var _ in Back()) yield return null;
        foreach (var _ in Wait(0.8f)) yield return null;
        crouch = player.Get<CombatMovementComponent>().Crouch;
        Report.Check("board.leaves", !player.Has<BoardWorkerComponent>() && crouch < 0.15f, $"at it {player.Has<BoardWorkerComponent>()}, crouch {crouch:0.00}");

        // ------------------------------------------------------------------ as if in a chair
        var chair = MachineStand.Spot(C.World, console, board: true).At + new Vector3D<double>(0.2, 0, 0.1);
        BalanceScenarios.Place(player, new Vector3((float)chair.X, (float)player.Get<TransformComponent>().Position.Y, (float)chair.Z), player.Get<CombatMovementComponent>().Yaw);
        foreach (var _ in Wait(0.3f)) yield return null;
        player.Add(new HeldInPlaceComponent());
        var seat = player.Get<TransformComponent>().Position;
        foreach (var _ in Click(() => Bay().Center)) yield return null;
        foreach (var _ in Wait(0.8f)) yield return null;
        double moved = (player.Get<TransformComponent>().Position - seat).Length;
        crouch = player.Get<CombatMovementComponent>().Crouch;
        Report.Check("held.board", player.Has<BoardWorkerComponent>() && moved < 0.05 && crouch < 0.15f, $"{clicks.Last}; moved {moved:0.00} m, crouch {crouch:0.00}");
        Sys<BoardWorkerSystem>().Leave(player);
        foreach (var _ in Wait(0.5f)) yield return null;
        foreach (var _ in Click()) yield return null;
        foreach (var _ in Wait(0.5f)) yield return null;
        moved = (player.Get<TransformComponent>().Position - seat).Length;
        Report.Check("held.controls", player.Has<MachineOperatorComponent>() && moved < 0.05, $"{clicks.Last}; moved {moved:0.00} m");
        foreach (var _ in Back()) yield return null;
        bool stays = player.Has<MachineOperatorComponent>();
        foreach (var _ in Click()) yield return null;
        Report.Check("held.leaves", stays && !player.Has<MachineOperatorComponent>(), $"still at it after a move key {stays}, after an Alt-click {player.Has<MachineOperatorComponent>()}");
        console.Get<TransformComponent>().Position += new Vector3D<double>(0, 0, -3);
        foreach (var _ in Wait(0.5f)) yield return null;
        foreach (var _ in Click(() => Bay().Center)) yield return null;
        foreach (var _ in Wait(0.3f)) yield return null;
        Report.Check("held.too-far", !player.Has<BoardWorkerComponent>() && !player.Has<MachineApproachComponent>(), clicks.Last);
        sp.Leave();

        // A tap on the back key.
        IEnumerable Back()
        {
            Input.InjectKey(Key.S, true);
            foreach (var _ in Wait(0.25f)) yield return null;
            Input.InjectKey(Key.S, false);
            foreach (var _ in Wait(0.3f)) yield return null;
        }
    }
}
