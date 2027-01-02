using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Systems.Planet;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Waits in the Sky map until the sun is in view, and looks at how far its light spreads in the lens.</summary>
[Scenario("sun", Renders = true)]
public static class SunScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        bool playing = ScenarioApp.Sys<SinglePlayerSystem>().Play("Sky");
        for (int i = 0; i < 6; i++) yield return null;
        foreach (var _ in SkyScenarios.LookSouth(ScenarioApp.Sys<SinglePlayerSystem>().PlayerEntity)) yield return null;
        var (solar, sky) = (ScenarioApp.Sys<SolarSystemSystem>(), ScenarioApp.Sys<SkySystem>());
        var place = solar.Place(default);

        // Where it is in the picture, from 0 to 1.
        Vector2? Seen(Vector3 direction)
        {
            var at = Vector4.Transform(new Vector4(RenderFrameContext.CameraPosition + direction * 1000f, 1f), RenderFrameContext.ViewProjectionMatrix);
            return at.W > 0f ? new Vector2(at.X, at.Y) / at.W * 0.5f + new Vector2(0.5f) : null;
        }
        bool found = false;
        for (double time = 0; playing && place != Entity.Null && !found && time < 400 * 86400.0; time += 600)
        {
            var toward = solar.Seen(place.Get<SkyPlaceComponent>(), time).First(s => s.Body.Star).Direction;
            if (toward.Y < 0.15f || Seen(toward) is not { } p || p.X is < 0.2f or > 0.8f || p.Y is < 0.15f or > 0.8f) continue;
            found = true;
            place.Get<SkyPlaceComponent>().Speed = 0;
            solar.SetTime(ref place.Get<SkyPlaceComponent>(), time);
        }
        if (!found) { Report.Check("glow", false, "the sun never came into view"); yield break; }
        for (int i = 0; i < 4; i++) yield return null;

        var bloom = EffectScenarios.Take(IoCManager.Resolve<PictureEffectsPass>().Bloom);
        var sun = Seen(sky.Seen.First(s => s.Body.Star).Direction)!.Value * new Vector2(bloom.Width, bloom.Height);
        // The mean light at a distance from it, as a share of the picture's height.
        float Around(float share) => Enumerable.Range(0, 32).Select(i => sun + new Vector2(MathF.Cos(i * MathF.PI / 16f), MathF.Sin(i * MathF.PI / 16f)) * share * bloom.Height)
            .Where(p => p.X >= 0f && p.Y >= 0f && p.X < bloom.Width && p.Y < bloom.Height).Average(p => bloom.At((int)p.X, (int)p.Y).X);
        var (near, wide, far) = (Around(0.02f), Around(0.07f), Around(0.15f));
        Report.Check("glow", bloom.Fine && near > 3f && wide > 0.5f && far < wide, $"sun at {sun}, light around it {near:0.00}, {wide:0.00} and {far:0.000}");
    }
}
