using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Uses a console in a hold without gravity, starting upside down, and stays at it through a hit.</summary>
[Scenario("machine-float", Small = true)]
public static class MachineFloatScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Hold");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        var console = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<MachineComponent, BoardBayComponent>(), (Entity e) => console = e);
        Report.Check("load", playing && player != Entity.Null && console != Entity.Null, sp.LastError ?? "");
        if (player == Entity.Null || console == Entity.Null) yield break;

        float height = Sys<GravitySystem>().Rules.CenterHeight;
        Vector3 Up() => Vector3.Transform(Vector3.UnitY, player.Get<TransformComponent>().Rotation);
        double Off(bool board) => (player.Get<TransformComponent>().Position - MachineStand.Spot(C.World, console, board).At + (MachineStand.Spot(C.World, console, board).Front * (board ? 0f : MachineStand.FloatNearer)).ToDouble()).Length;
        float Facing() => Vector3.Dot(Vector3.Transform(Vector3.UnitZ, player.Get<TransformComponent>().Rotation), -MachineStand.Spot(C.World, console).Front);
        string How() => $"{Off(false):0.00} m from the controls' place, {Off(true):0.00} m from the board's, up {Up()}, facing {Facing():0.00}, {player.Get<CombatMovementComponent>().Mode}";
        var clicks = Sys<AltClickSystem>();

        // Feet up, a way in front of it.
        var (spot, front) = MachineStand.Spot(C.World, console);
        void Flip()
        {
            var middle = spot + (front * 1f + Vector3.UnitY * 1.6f).ToDouble();
            var over = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI);
            Sys<SpaceSystem>().Cross(player, middle + new Vector3D<double>(0, height, 0), over * Quaternion.Inverse(player.Get<TransformComponent>().Rotation));
            player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
            player.Get<FloatingComponent>().Spin = Vector3.Zero;
        }
        Flip();
        yield return null;
        float before = Up().Y;
        foreach (var _ in MachineStandScenarios.ClickOn(player, () => MachineInteraction.PickPoint(console.Get<TransformComponent>(), console.Get<MachineComponent>()), console)) yield return null;
        for (float t = 0; t < 4f && !player.Has<MachineOperatorComponent>(); t += LastDelta) yield return null;
        bool on = player.Has<MachineOperatorComponent>();
        foreach (var _ in Wait(3f)) yield return null;
        Report.Check("controls", before < -0.9f && on && player.Has<MachineOperatorComponent>() && Off(false) < 0.25 && Up().Y > 0.98f && Facing() > 0.98f, $"up was {before:0.00}; {clicks.Last}; {How()}");

        player.Get<CombatMovementComponent>().PendingHitVelocity = new Vector3(0.8f, 0.2f, 0.5f);
        double most = 0;
        for (float t = 0; t < 3f; t += LastDelta) { yield return null; most = Math.Max(most, Off(false)); }
        Report.Check("hit", most > 0.03 && player.Has<MachineOperatorComponent>() && Off(false) < 0.25 && Up().Y > 0.98f, $"knocked {most:0.00} m off; {How()}");

        player.Get<TransformComponent>().Position += new Vector3D<double>(0, 0, 4);
        yield return null;
        yield return null;
        Report.Check("too-far", !player.Has<MachineOperatorComponent>(), How());

        Flip();
        yield return null;
        foreach (var _ in MachineStandScenarios.ClickOn(player, () => BoardBays.FrameOf(console.Get<TransformComponent>(), console.Get<BoardBayComponent>()).Center, console)) yield return null;
        string said = clicks.Last;
        foreach (var _ in Wait(4f)) yield return null;
        Report.Check("board", player.Has<BoardWorkerComponent>() && Off(true) < 0.25 && Up().Y > 0.98f && Facing() > 0.98f, $"{said}; {How()}");
        sp.Leave();
    }
}
