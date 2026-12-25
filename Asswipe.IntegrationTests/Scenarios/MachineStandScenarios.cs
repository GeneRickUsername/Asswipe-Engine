using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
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
        IEnumerable Click()
        {
            player.Get<AimComponent>().Yaw = 0f;
            Input.InjectKey(Key.AltLeft, true);
            foreach (var _ in Wait(0.3f)) yield return null;
            var panel = MachineInteraction.PickPoint(console.Get<TransformComponent>(), console.Get<MachineComponent>());
            var size = Input.FramebufferSize;
            Vector2 best = default;
            float least = float.MaxValue;
            for (int x = 0; x < 48; x++)
                for (int y = 0; y < 27; y++)
                {
                    var at = new Vector2((x + 0.5f) / 48f * size.X, (y + 0.5f) / 27f * size.Y);
                    Input.InjectCursor(at);
                    if (!EditorViewport.TryMouseRay(out var eye, out var dir)) continue;
                    var to = (panel - eye).ToFloat();
                    float miss = Vector3.Dot(to, dir) > 0f ? Vector3.Cross(dir, to).Length() : float.MaxValue;
                    if (miss < least) (least, best) = (miss, at);
                }
            Input.InjectCursor(best);
            Input.InjectMouseButton(MouseButton.Left, true);
            yield return null;
            yield return null;
            Input.InjectMouseButton(MouseButton.Left, false);
            Input.InjectKey(Key.AltLeft, false);
            yield return null;
        }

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

        // ------------------------------------------------------------------ one hand keeps the lever, the other goes to the panel
        var lever = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (Entity e, ref MachineControlComponent c) => { if (c.Machine == console && c.Kind == ControlKind.Lever) lever = e; });
        var t = console.Get<TransformComponent>();
        var m = console.Get<MachineComponent>();
        var first = HandsSystem.Active(player);
        var control = lever.Get<MachineControlComponent>();
        var handle = MachineCursor.PanelPoint(in t, in m, MachineControlGeometry.LocalHandle(in control, control.Value));
        // The camera looks at an angle: find where on the panel the lever is seen.
        for (int i = 0; i < 60 && player.Get<MachineOperatorComponent>().Hover != lever; i++)
        {
            player.Get<MachineOperatorComponent>().Cursor = handle + new Vector2((i % 10 - 5) * 0.03f, (i / 10 - 3) * 0.04f);
            yield return null;
        }
        Input.InjectKey(Key.J, true);
        foreach (var _ in Wait(0.7f)) yield return null;
        bool took1 = player.Get<MachineOperatorComponent>().Grab == lever;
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
        sp.Leave();
    }
}
