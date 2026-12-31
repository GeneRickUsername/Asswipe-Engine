using System.Collections;
using System.Numerics;
using Arch.Core;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Hangs a lamp in front of the camera in the Sky map, and then under the ground.</summary>
[Scenario("glare", Renders = true)]
public static class GlareScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        ScenarioApp.Sys<SinglePlayerSystem>().Play("Sky");
        for (int i = 0; i < 12; i++) yield return null;

        var effects = IoCManager.Resolve<PictureEffectsPass>();
        Vector3 eye = RenderFrameContext.CameraPosition, up = RenderFrameContext.CameraUp, right = RenderFrameContext.CameraRight, way = RenderFrameContext.CameraForward;
        Vector3 shown = eye + way * 3f + up * 0.7f + right * 0.9f, buried = eye + way * 12f - Vector3.UnitY * 12f;

        // The light in the bloom at a place in the picture, given in heights of the picture from where a lamp is.
        float At(EffectScenarios.Picture bloom, Vector3 lamp, Vector2 off)
        {
            var at = Vector4.Transform(new Vector4(lamp, 1f), RenderFrameContext.ViewProjectionMatrix);
            var p = (new Vector2(at.X, at.Y) / at.W * 0.5f + new Vector2(0.5f)) * new Vector2(bloom.Width, bloom.Height) + off * bloom.Height;
            return bloom.At(Math.Clamp((int)p.X, 0, bloom.Width - 1), Math.Clamp((int)p.Y, 0, bloom.Height - 1)).X;
        }
        Entity Lamp(Vector3 at) => ScenarioApp.C.World.Create(
            new TransformComponent { Position = at.ToDouble(), Rotation = Quaternion.Identity, Scale = Vector3.One, WorldMatrix = Silk.NET.Maths.Matrix4X4.CreateTranslation(at.ToDouble()) },
            new LightComponent { LightType = LightType.Point, Color = Vector3.One, Intensity = 6f, Range = 5f });

        var before = EffectScenarios.Take(effects.Bloom);
        var lamp = Lamp(shown);
        for (int i = 0; i < 4; i++) yield return null;
        var with = EffectScenarios.Take(effects.Bloom);
        float More(Vector2 off) => At(with, shown, off) - At(before, shown, off);
        var (middle, above, beside) = (More(default), More(new Vector2(0f, 0.15f)), More(new Vector2(0.15f, 0f)));
        Report.Check("shines", with.Fine && middle > 2f && beside > above * 2f && beside > 0.05f, $"{middle:0.00} in the middle, {beside:0.000} in its streak and {above:0.000} above it");

        ScenarioApp.C.World.Destroy(lamp);
        lamp = Lamp(buried);
        for (int i = 0; i < 4; i++) yield return null;
        var under = EffectScenarios.Take(effects.Bloom);
        Report.Check("hidden", effects.Glares.Count > 0 && At(under, buried, default) - At(before, buried, default) < 0.1f, $"{At(under, buried, default) - At(before, buried, default):0.000} more light where one is under the ground, {effects.Glares.Count} gathered");
        ScenarioApp.C.World.Destroy(lamp);
    }
}
