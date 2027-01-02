using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Machines;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Holds glass in front of a white board with a glowing spot on it, close to the camera in the Station map.</summary>
[Scenario("glass", Renders = true)]
public static class GlassScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var settings = ScenarioApp.Sys<GraphicsSettingsSystem>().Current;
        var (glass, deferred, probes) = (IoCManager.Resolve<GlassPass>(), IoCManager.Resolve<DeferredRenderPass>(), ScenarioApp.Sys<BounceLightSystem>().Pass);
        settings.DepthOfField = settings.HeatHaze = settings.Bloom = settings.LensFlares = settings.LampHalos = false;
        bool playing = ScenarioApp.Sys<SinglePlayerSystem>().PlayOnGround("Station");
        IEnumerable Wait(int frames) { for (int i = 0; i < frames; i++) yield return null; }
        // Let CharacterRigSystem finish its ArenaBlend / posture settle (0.5 s simulated, not just 25 fast Release frames).
        for (float t = 0; t < 0.7f; t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(5)) yield return null;
        EffectScenarios.Picture Lit() => EffectScenarios.Take(deferred.HdrTarget, ImageLayout.ShaderReadOnlyOptimal);

        // Everything is placed from where the camera is now: x right, y up, z away from it.
        var (eye, right, up, way) = (RenderFrameContext.CameraPosition, RenderFrameContext.CameraRight, RenderFrameContext.CameraUp, RenderFrameContext.CameraForward);
        var turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, -way.X, -way.Y, -way.Z, 0, 0, 0, 0, 1));
        uint cube = ScenarioApp.Sys<MapBrushSystem>().CubeMesh(Vector4.One);
        Vector3 At(Vector3 place) => eye + right * place.X + up * place.Y + way * place.Z;
        TransformComponent Place(Vector3 place, Vector3 size) => new()
        {
            Position = At(place).ToDouble(), Rotation = turn, Scale = size,
            WorldMatrix = (Matrix4x4.CreateScale(size) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(At(place))).ToGeneric().As<double>()
        };
        Entity Box(Vector3 place, Vector3 size, MaterialSlot slot) => ScenarioApp.C.World.Create(Place(place, size), new RenderMeshComponent { MeshId = cube }, new MaterialComponent { Slots = [slot] });
        static MaterialSlot Pane(Vector3 color, float ior = 1f) => new(SurfaceMaterial.Glass, color, color, color) { Ior = ior };
        var sheet = new Vector3(0.4f, 0.4f, 0.004f);

        var white = new MaterialSlot(SurfaceMaterial.Leather, Vector3.One, Vector3.One, Vector3.One);
        Box(new Vector3(0, 0, 0.8f), new Vector3(3f, 3f, 0.02f), white);
        Box(new Vector3(0, 0, 0.785f), new Vector3(0.04f, 0.04f, 0.01f), white with { ColorA = Vector3.UnitY, ColorB = Vector3.UnitY, ColorC = Vector3.UnitY, Glow = 30f });
        var lamp = ScenarioApp.C.World.Create(Place(new Vector3(0.6f, 0f, 0.5f), Vector3.One), new LightComponent { LightType = LightType.Point, Color = Vector3.One, Intensity = 6f, Range = 5f });
        foreach (var _ in Wait(4)) yield return null;

        static bool Bright(Vector4 p) => p.Y > 4f * MathF.Max(p.X, p.Z) && p.Y > 1f;
        var bare = Lit();
        int spot = bare.All.Count(Bright);
        Vector4 Beside(EffectScenarios.Picture p) => p.At(p.Width / 2 + p.Height / 8, p.Height / 2); // on the board, next to the spot
        Report.Check("scene", playing && spot > 20, $"{spot} pixels of the spot, the board {Beside(bare)}, eye {eye}");

        // UV1.x goes from 0 to 1 over the slots.
        var green = white with { ColorA = Vector3.UnitY, ColorB = Vector3.UnitY, ColorC = Vector3.UnitY, Glow = 30f };
        var meshes = IoCManager.Resolve<VulkanMeshManager>();
        string wrong = string.Empty;
        foreach (var (along, slots, slot) in new[] { (0f, 2, 0), (0.49f, 2, 0), (0.5f, 2, 1), (0.5f, 4, 2), (0.75f, 4, 3), (1f, 4, 3) })
        {
            var (corners, faces) = MapBrushSystem.BuildCube(Vector4.One);
            uint mesh = meshes.UploadDynamicMesh(corners.Select(v => v with { UV1 = new Vector2(along, 0f) }).ToArray(), faces);
            var box = Box(new Vector3(0, 0, 0.4f), sheet, white);
            box.Get<RenderMeshComponent>().MeshId = mesh;
            box.Get<MaterialComponent>().Slots = Enumerable.Range(0, slots).Select(i => i == slot ? green : white).ToList();
            foreach (var _ in Wait(3)) yield return null;
            if (Lit().All.Count(Bright) < 500) wrong += $" {along} of {slots} isn't {slot}";
            ScenarioApp.C.World.Destroy(box);
        }
        Report.Check("slots", wrong.Length == 0, wrong);
        foreach (var _ in Wait(3)) yield return null;

        // A plain pane colours what is behind it, and leaves it where it is.
        var pane = Box(new Vector3(0, 0, 0.4f), sheet, Pane(new Vector3(1f, 0.25f, 0.25f)));
        foreach (var _ in Wait(3)) yield return null;
        var red = Lit();
        int covered = glass.Shown == null ? 0 : EffectScenarios.Take(glass.Shown).All.Count(p => p.W > 0.5f), same = red.All.Count(p => p.Y > 1f && p.Y > 1.5f * MathF.Max(p.X, p.Z));
        Vector4 tinted = Beside(red), plain = Beside(bare);
        Report.Check("tint", red.Fine && covered > 500 && tinted.Y < 0.5f * plain.Y && tinted.X > 0.8f * plain.X && Math.Abs(same - spot) < spot * 0.25f, $"{covered} pixels of glass; {plain} behind it is {tinted}, the spot {spot} and {same}");

        // A widget on the board is behind the pane too: coloured by it, not drawn over it.
        var widget = IoCManager.Resolve<PrototypeManager>().SpawnWidget("StatusScreenPanel");
        widget.Get<WidgetPanelComponent>().Color = Vector4.One;
        ScenarioApp.C.World.Add(widget, new WorldPanelComponent
        {
            Pixels = new Vector2(100f), Size = new Vector2(1f), At = BoardFrame.From(At(new Vector3(0f, 0f, 0.77f)).ToDouble(), turn)
        });
        foreach (var _ in Wait(3)) yield return null;
        var screen = Beside(Lit());
        pane.Get<MaterialComponent>().Slots![0] = Pane(Vector3.One);
        foreach (var _ in Wait(3)) yield return null;
        var clear = Beside(Lit());
        ScenarioApp.C.World.Get<WorldPanelComponent>(widget).At = BoardFrame.From(At(new Vector3(0f, 0f, 0.85f)).ToDouble(), turn);
        foreach (var _ in Wait(3)) yield return null;
        var hidden = Beside(Lit());
        IoCManager.Resolve<PrototypeManager>().DespawnWidget(widget);
        Report.Check("screen", clear.X > 0.9f && clear.Y > 0.9f && screen.X > 0.9f && screen.Y < 0.5f * screen.X && Vector4.Distance(hidden, plain) < 0.15f * plain.Length(), $"a white widget is {clear} through clear glass, {screen} through red, and {hidden} behind the board, which is {plain}");

        // One bend: an index of 3 makes things three times as large, nine times the area. The bend starts at the glass, halfway to the spot.
        pane.Get<MaterialComponent>().Slots![0] = Pane(Vector3.One, 3f);
        foreach (var _ in Wait(3)) yield return null;
        int large = Lit().All.Count(Bright);
        float grown = MathF.Sqrt(large / (float)spot), due = 0.78f / (0.4f + 0.38f / 3f);
        Report.Check("bend", MathF.Abs(grown - due) < due * 0.12f, $"{large} pixels of the spot, {grown:0.00} times as wide, {due:0.00} by the angles");

        // Three panes: two may be passed, then three.
        pane.Get<MaterialComponent>().Slots![0] = Pane(Vector3.One);
        var more = new[] { 0.45f, 0.5f }.Select(z => Box(new Vector3(0, 0, z), sheet, Pane(Vector3.One))).ToArray();
        settings.GlassPasses = 2;
        foreach (var _ in Wait(3)) yield return null;
        int two = Lit().All.Count(Bright);
        settings.GlassPasses = 3;
        foreach (var _ in Wait(3)) yield return null;
        int three = Lit().All.Count(Bright);
        settings.GlassPasses = 2;
        Report.Check("passes", two == 0 && three > spot / 2, $"through three panes {two} pixels of the spot are seen with a limit of 2, {three} with 3");

        // Light: a red pane between the lamp and the board, out of the way of the camera, then something solid there.
        foreach (var e in more.Append(pane)) ScenarioApp.C.World.Destroy(e);
        foreach (var _ in Wait(3)) yield return null;
        var free = Beside(Lit());
        var filter = Box(new Vector3(0.4f, 0f, 0.65f), new Vector3(0.4f, 0.4f, 0.01f), Pane(new Vector3(1f, 0f, 0f)));
        foreach (var _ in Wait(3)) yield return null;
        var through = Beside(Lit());
        filter.Get<MaterialComponent>().Slots![0] = white;
        foreach (var _ in Wait(3)) yield return null;
        var dark = Beside(Lit());
        Report.Check("light", through.X - dark.X > 0.8f * (free.X - dark.X) && through.Y - dark.Y < 0.2f * (free.Y - dark.Y) && free.X > dark.X * 1.2f, $"the board is {free}, {through} through red glass and {dark} behind something solid");

        // Every limit on bounces draws, and what is remembered gets traced again.
        ScenarioApp.C.World.Destroy(filter);
        bool fine = true, again = true;
        foreach (int bounces in new[] { 0, 2, -1 })
        {
            foreach (var _ in Wait(2)) yield return null;
            long before = probes.Traced;
            settings.LightBounces = bounces;
            foreach (var _ in Wait(3)) yield return null;
            fine &= Lit().Fine && probes.Limits.Bounces == bounces;
            again &= probes.Traced > before;
        }
        Report.Check("bounces", fine && again, "drawn without bounces, with two and without a limit");
        ScenarioApp.C.World.Destroy(lamp);
    }
}
