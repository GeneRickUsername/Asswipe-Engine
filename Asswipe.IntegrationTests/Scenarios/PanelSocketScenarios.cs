using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Puts a wiring panel into the side of a car console with the mouse, and walks up to it.</summary>
[Scenario("panel-sockets", Small = true)]
public static class PanelSocketScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        var console = C.PrototypeManager.SpawnFromPrototype("CarConsole");
        // Its left side to the player.
        console.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Vector3D<double>(1.8, 0, 0);
        foreach (var _ in Wait(0.5f)) yield return null;
        // The model is loaded, so its sockets were read before the client forgot which it was.
        var names = PanelSockets.Of(console).Select(s => s.Name).ToList();
        Report.Check("load", playing && !console.Has<LoadMeshComponent>() && names.SequenceEqual(["", "back", "left", "right"]), string.Join(", ", names));
        if (names.Count < 4) yield break;

        BoardFrame Left() => PanelSockets.FrameOf(console.Get<TransformComponent>(), PanelSockets.Of(console)[2]);
        // The work can go wrong and use up the mount: then with another.
        int mounts = 0;
        for (; mounts < 6 && !console.Has<BoardBayComponent>(); mounts++)
        {
            var mount = C.PrototypeManager.SpawnFromPrototype("BoardMount");
            mount.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Vector3D<double>(0, 1, 0);
            Sys<HandReachSystem>().Grab(player, mount);
            for (float w = 0; w < 4f && HandReachSystem.Busy(player); w += LastDelta) yield return null;
            var to = console.Get<TransformComponent>().Position - player.Get<TransformComponent>().Position;
            player.Get<AimComponent>().Yaw = CombatMovementSystem.YawOf(Vector3.UnitY, new Vector3((float)to.X, 0f, (float)to.Z));
            player.Get<AimComponent>().Pitch = 0f;
            Input.InjectKey(Key.AltLeft, true);
            foreach (var _ in Wait(0.3f)) yield return null;
            Input.InjectCursor(MachineStandScenarios.Pixel(Left().Center));
            Input.InjectMouseButton(MouseButton.Right, true);
            for (float w = 0; w < 8f && !console.Has<BoardBayComponent>() && mount.IsAlive(); w += LastDelta) yield return null;
            Input.InjectMouseButton(MouseButton.Right, false);
            Input.InjectKey(Key.AltLeft, false);
            foreach (var _ in Wait(0.2f)) yield return null;
        }
        bool there = console.Has<BoardBayComponent>() && console.Get<BoardBayComponent>().Socket == "left";
        Report.Check("mounts", there, $"after {mounts} mounts");
        if (!there) yield break;

        foreach (var _ in MachineStandScenarios.ClickOn(player, () => Left().Center, console)) yield return null;
        string said = Sys<AltClickSystem>().Last;
        for (float w = 0; w < 8f && player.Has<MachineApproachComponent>(); w += LastDelta) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        var off = player.Get<TransformComponent>().Position - MachineStand.Spot(C.World, console, board: true).At;
        double far = new Vector2D<double>(off.X, off.Z).Length;
        Report.Check("arrives", player.Has<BoardWorkerComponent>() && far < 0.25, $"{said}; {far:0.00} m from its spot");
    }
}
