using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;
using static Asswipe.IntegrationTests.Scenarios.ChipScenarios;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Holds a PDA and a tool up to the eyes, clicks on the PDA's glass, and lowers them again.</summary>
[Scenario("close-look", Small = true)]
public static class CloseLookScenarios
{
    static Vector3D<double> At(Entity e) => SkeletonHierarchy.ComputeWorldMatrix(e).GetTranslation();

    /// <summary>How far from the player's head the camera is, and where in its view something is (right, up, ahead).</summary>
    static (double Head, Vector3 Seen, float Fov) Look(Entity player, Entity thing)
    {
        var camera = player.Get<CharacterRigComponent>().Camera;
        var t = camera.Get<TransformComponent>();
        var seen = Vector3.Transform((At(thing) - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
        return ((At(SkeletonHierarchy.BoneMap(player)["head"]) - t.Position).Length, seen with { Z = -seen.Z }, camera.Get<CameraComponent>().FieldOfView);
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 10; i++) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player != Entity.Null, sp.LastError ?? "");
        if (player == Entity.Null) yield break;

        // ------------------------------------------------------------------ a PDA
        var pda = Spawn("Pda");
        foreach (var _ in Hold(player, pda)) yield return null;
        foreach (var _ in Wait(1f)) yield return null;
        var before = Look(player, pda);
        var (heldAt, heldTurn) = (pda.Get<TransformComponent>().Position, pda.Get<TransformComponent>().Rotation);
        foreach (var _ in Press(Key.P)) yield return null;
        foreach (var _ in Wait(1f)) yield return null;
        var now = Look(player, pda);
        Report.Check("look.eyes", CloseLookView.Active(player) && before.Head > 1 && now.Head < 0.3 && now.Fov < before.Fov * 0.7f, $"camera from the head {before.Head:0.00} -> {now.Head:0.00} m, fov {before.Fov:0} -> {now.Fov:0}");
        var glass = Sys<PageScreenViewSystem>().PanelOf(ScreenOf(pda)).Get<WorldPanelComponent>();
        var eye = player.Get<CharacterRigComponent>().Camera.Get<TransformComponent>();
        float faces = Vector3.Dot(glass.At.Normal, Vector3.Transform(Vector3.UnitZ, eye.Rotation)), up = Vector3.Dot(glass.At.Up, Vector3.Transform(Vector3.UnitY, eye.Rotation));
        Report.Check("look.item", MathF.Abs(now.Seen.X) < 0.02f && MathF.Abs(now.Seen.Y) < 0.02f && now.Seen.Z is > 0.25f and < 0.35f && faces > 0.99f && up > 0.99f, $"at {now.Seen} of the view, facing {faces:0.00}, up {up:0.00}");
        double off = (At(HandsSystem.Active(player)) - At(pda)).Length;
        Report.Check("look.hand", off is > 0.05 and < 0.15, $"hand {off:0.00} m from it");

        var screen = Sys<PageScreenViewSystem>().PanelOf(ScreenOf(pda));
        var row = screen.Get<WidgetComponent>().Children.FindIndex(r => r.Get<WidgetTextComponent>().Text.Contains("NEW NOTE"));
        float share = (row + 0.5f) / screen.Get<WidgetComponent>().Children.Count;
        // In this tiny window the typing bar would cover the line.
        WidgetTree.GetRoot(Named("Typing")).Get<WidgetRectComponent>().Position = new Vector2(0f, 5000f);
        foreach (var _ in MachineStandScenarios.ClickOn(player, () => screen.Get<WorldPanelComponent>() is var p ? p.At.World(new Vector2(0f, (0.5f - share) * p.Size.Y)) : default, Entity.Null)) yield return null;
        var under = Sys<WidgetInteractionSystem>().HoveredWidget;
        string on = under == Entity.Null ? "nothing" : $"{under.Get<WidgetComponent>().Name} of {WidgetTree.GetRoot(under).Get<WidgetComponent>().Name}";
        foreach (var _ in Wait(0.4f)) yield return null;
        var field = Named("Typing");
        if (field != Entity.Null) field.Get<WidgetTextComponent>().Text = "Up close";
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("look.click", row >= 0 && Says(pda).Contains("Up close_") && !screen.Get<WorldPanelComponent>().InFront && CloseLookView.Active(player), $"row {row}, clicked at {Input.MousePosition} on {on}: {Says(pda)}");

        // The first Escape is for the typing.
        foreach (var _ in Press(Key.Escape)) yield return null;
        foreach (var _ in Press(Key.Escape)) yield return null;
        foreach (var _ in Wait(0.6f)) yield return null;
        var after = Look(player, pda);
        var t = pda.Get<TransformComponent>();
        Report.Check("look.escape", !CloseLookView.Active(player) && Math.Abs(after.Head - before.Head) < 0.3 && (t.Position - heldAt).Length < 1e-4 && MathF.Abs(Quaternion.Dot(t.Rotation, heldTurn)) > 0.9999f &&
            !Sys<DevicePanelSystem>().IsOpen && Sys<UiScreenSystem>().CurrentScreen.Length == 0, $"camera {after.Head:0.00} m from the head, menu '{Sys<UiScreenSystem>().CurrentScreen}'");

        Touch(pda, "DONE");
        foreach (var _ in Wait(0.4f)) yield return null;
        foreach (var _ in Press(Key.P)) yield return null;
        foreach (var _ in Wait(0.6f)) yield return null;
        bool looked = CloseLookView.Active(player);
        foreach (var _ in Press(Key.I)) yield return null;
        foreach (var _ in Wait(0.6f)) yield return null;
        Report.Check("look.lift", looked && !CloseLookView.Active(player) && Sys<DevicePanelSystem>().IsOpen && screen.Get<WorldPanelComponent>().InFront, $"looked {looked}, now {CloseLookView.Active(player)}");
        foreach (var _ in Press(Key.I)) yield return null;

        // ------------------------------------------------------------------ a tool
        Sys<HandsSystem>().LetGo(player, pda);
        sp.DespawnEntity(pda);
        var tool = Spawn("Scalpel");
        foreach (var _ in Hold(player, tool)) yield return null;
        foreach (var _ in Wait(0.6f)) yield return null;
        foreach (var _ in Press(Key.P)) yield return null;
        foreach (var _ in Wait(0.8f)) yield return null;
        now = Look(player, tool);
        Report.Check("tool.looks", CloseLookView.Active(player) && now.Head < 0.3 && now.Seen.Z is > 0.25f and < 0.35f && MathF.Abs(now.Seen.X) < 0.02f, $"at {now.Seen}, camera {now.Head:0.00} m from the head");
        foreach (var _ in MachineStandScenarios.ClickOn(player, () => At(tool), Entity.Null)) yield return null;
        Input.InjectKey(Key.AltLeft, true);
        foreach (var _ in MachineStandScenarios.ClickOn(player, () => At(tool), Entity.Null)) yield return null;
        foreach (var _ in Wait(0.3f)) yield return null;
        Report.Check("tool.click", CloseLookView.Active(player) && Holds(player, tool), $"looking {CloseLookView.Active(player)}, held {Holds(player, tool)}");
        Input.InjectKey(Key.W, true);
        foreach (var _ in Wait(0.6f)) yield return null;
        Input.InjectKey(Key.W, false);
        Report.Check("tool.walks", !CloseLookView.Active(player) && Look(player, tool).Head > 1, $"looking {CloseLookView.Active(player)}");

        // ------------------------------------------------------------------ something that doesn't say how it is looked at
        Sys<HandsSystem>().LetGo(player, tool);
        sp.DespawnEntity(tool);
        var coin = Spawn("PennyCoin");
        foreach (var _ in Hold(player, coin)) yield return null;
        foreach (var _ in Wait(0.5f)) yield return null;
        foreach (var _ in Press(Key.P)) yield return null;
        foreach (var _ in Wait(0.3f)) yield return null;
        Report.Check("plain.looks", Holds(player, coin) && CloseLookView.Active(player), $"held {Holds(player, coin)}");
    }
}
