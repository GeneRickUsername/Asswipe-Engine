using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Effects;
using Asswipe.Client.Systems.Planet;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Puts the player at the far mouth in the Sky map, almost 4 km from the world's origin, where floats step by a quarter of a millimetre. Nothing may shake there that doesn't at the
/// origin, and the stars stay points.</summary>
[Scenario("distant", Renders = true)]
public static class DistantScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    /// <summary>How far (mm) things are from moving evenly between frames: the camera from the player, and the player's bones.</summary>
    private sealed class Motion
    {
        public float Camera, Bones, Feet;
    }

    private static IEnumerable Watch(Entity player, bool walks, Motion found)
    {
        var bones = new List<Entity>();
        void Find(Entity e, int deep)
        {
            if (deep > 40 || !e.IsAlive()) return;
            if (e.Has<BoneComponent>()) bones.Add(e);
            if (e.Has<ChildrenComponent>() && e.Get<ChildrenComponent>().Entities is { } children) foreach (var child in children) Find(child, deep + 1);
        }
        Find(player, 0);
        var camera = player.Get<CharacterRigComponent>().Camera;
        Vector3 way = CombatMovementSystem.Forward(CombatMovementSystem.UpOf(player), player.Get<CombatMovementComponent>().Yaw);
        var seen = new List<Vector3D<double>[]>();
        for (int i = 0; i < 40; i++)
        {
            if (walks) player.Get<CombatMovementComponent>().Velocity = way * 2f;
            yield return null;
            var at = player.Get<TransformComponent>().Position;
            seen.Add([at, camera.Get<TransformComponent>().Position - at, .. bones.Select(b => b.Get<TransformComponent>().WorldMatrix.GetTranslation() - at)]);
        }
        float Uneven(int which)
        {
            var steps = Enumerable.Range(10, seen.Count - 10).Select(i => (float)(seen[i][which] - seen[i - 1][which] * 2.0 + seen[i - 2][which]).Length * 1000f).Order().ToList();
            return steps[steps.Count / 2];
        }
        (found.Feet, found.Camera, found.Bones) = (Uneven(0), Uneven(1), Enumerable.Range(2, bones.Count).Average(Uneven));
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, settings) = (Sys<SinglePlayerSystem>(), Sys<GraphicsSettingsSystem>().Current);
        bool playing = sp.Play("Sky");
        for (int i = 0; i < 60; i++) yield return null;
        var player = sp.PlayerEntity;
        var holes = Sys<WormholeSystem>();
        holes.Rules.Detail = 0.12f; // the test has no graphics card
        Report.Check("load", playing && player.IsAlive() && holes.Open.Count == 2, $"{sp.LastError} {holes.Open.Count} mouths");
        if (!player.IsAlive() || holes.Open.Count != 2) yield break;
        var ground = Sys<GroundSystem>();
        ground.Nearest(default, out var frame);

        Motion near = new(), nearWalk = new(), far = new(), farWalk = new();
        foreach (var _ in Watch(player, false, near)) yield return null;
        foreach (var _ in Watch(player, true, nearWalk)) yield return null;

        // Beside the far mouth, standing as one does there, and looking away from it.
        var mouth = holes.Open.MaxBy(h => h.Near.Center.Length);
        Vector3 up = Vector3.Normalize((mouth.Near.Center - frame.Middle).ToFloat()), front = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        var to = mouth.Near.Center + (front * 12f).ToDouble();
        to += (up * (float)(0.02 - ground.Over(to))).ToDouble();
        var stands = Quaternion.Normalize(QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up));
        Sys<SpaceSystem>().Cross(player, to, Quaternion.Concatenate(Quaternion.Conjugate(player.Get<TransformComponent>().Rotation), stands));
        player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        player.Get<AimComponent>().Yaw = player.Get<CombatMovementComponent>().Yaw = CombatMovementSystem.YawOf(up, front);
        for (int i = 0; i < 100; i++) yield return null;
        foreach (var _ in Watch(player, false, far)) yield return null;
        foreach (var _ in Watch(player, true, farWalk)) yield return null;
        string Told(Motion m) => $"camera {m.Camera:0.000}, bones {m.Bones:0.000}, feet {m.Feet:0.000}";
        Report.Check("steady", far.Camera < near.Camera + 0.02f && farWalk.Camera < nearWalk.Camera + 0.05f && far.Bones < near.Bones + 0.05f,
            $"uneven by (mm) standing at the origin: {Told(near)}; {player.Get<TransformComponent>().Position.Length / 1000:0.0} km off: {Told(far)}; walking at the origin: {Told(nearWalk)}; off: {Told(farWalk)}");

        // Midnight there, looking up.
        var solar = Sys<SolarSystemSystem>();
        ref var sky = ref solar.Place(default).Get<SkyPlaceComponent>();
        sky.Speed = 0;
        double time = 0;
        float Sun(in SkyPlaceComponent place, double at) => Vector3.Dot(solar.Seen(place, at).First(s => s.Body.Star).Direction, up);
        while (time < 3 * 86400.0 && Sun(sky, time) > -0.5f) time += 600;
        solar.SetTime(ref sky, time);
        (settings.LampHalos, settings.LensFlares, settings.HeatHaze, settings.DepthOfField) = (false, false, false, true);
        var focus = Sys<CameraFocusSystem>();
        for (int i = 0; i < 90; i++) { player.Get<AimComponent>().Pitch = 1.2f; yield return null; }
        var picture = SkyScenarios.Take();
        // Every star is one point: bright in the middle, dark two pixels away on every side.
        int stars = 0, smeared = 0;
        for (int y = 3; y < picture.Height / 2; y++)
            for (int x = 3; x < picture.Width - 3; x++)
            {
                float l = picture.Light(x, y);
                if (l < 0.03f || l < picture.Light(x - 1, y) || l < picture.Light(x + 1, y) || l < picture.Light(x, y - 1) || l < picture.Light(x, y + 1)) continue;
                stars++;
                float round = MathF.Max(MathF.Max(picture.Light(x - 3, y), picture.Light(x + 3, y)), MathF.Max(picture.Light(x, y - 3), picture.Light(x, y + 3)));
                if (round > l * 0.3f) smeared++;
            }
        Report.Check("stars", stars > 20 && smeared < stars / 10, $"{stars} stars, {smeared} smeared, looking {Vector3.Dot(RenderFrameContext.CameraForward, up):0.00} up");

        var effects = IoCManager.Resolve<PictureEffectsPass>();
        var lit = EffectScenarios.Take(IoCManager.Resolve<DeferredRenderPass>().HdrTarget, ImageLayout.ShaderReadOnlyOptimal);
        float soft = EffectScenarios.Take(effects.Shaped).Off(lit);
        var blur = effects.Focus;
        settings.DepthOfField = false;
        for (int i = 0; i < 4; i++) yield return null;
        float without = EffectScenarios.Take(effects.Shaped).Off(EffectScenarios.Take(IoCManager.Resolve<DeferredRenderPass>().HdrTarget, ImageLayout.ShaderReadOnlyOptimal));
        Report.Check("sharp", soft < without + 0.0005f, $"{soft:P2} of the pixels are softer than drawn, {without:P2} without depth of field; focused at {focus.Distance:0} m, sharp from {blur.X:0} to {blur.Y:0} m");
        sp.Leave();
    }
}
