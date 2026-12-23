using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Planet;

/// <summary>
/// Tells <see cref="AtmospherePass"/> what sky to draw: the air of the planet nearest the camera, lit by the first
/// directional light. Also the <c>sun</c> and <c>sky</c> console commands.
/// </summary>
public sealed partial class SkySystem : EntitySystem
{
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    private static readonly QueryDescription Lights = new QueryDescription().WithAll<LightComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Before VulkanRenderSystem records the sky.</summary>
    public override int Order => -10;

    public override void RegisterSystem()
    {
        _console.Commands.Register("sun", "sun <elevation degrees> [bearing degrees]",
            "Move the sun: 90 is straight up (+Y), 0 on the horizon; bearing 0 is toward +Z.", ctx =>
        {
            if (ctx.Args.Length < 1 || !float.TryParse(ctx.Args[0], CultureInfo.InvariantCulture, out float elevation))
            {
                ctx.Error("Usage: sun <elevation degrees> [bearing degrees]");
                return;
            }
            float bearing = 0f;
            if (ctx.Args.Length > 1 && !float.TryParse(ctx.Args[1], CultureInfo.InvariantCulture, out bearing))
            {
                ctx.Error($"'{ctx.Args[1]}' is not a number.");
                return;
            }
            Entity sun = Sun();
            if (sun == Entity.Null) { ctx.Error("There is no directional light here."); return; }
            ref var t = ref Core.World.Get<TransformComponent>(sun);
            // A light shines along -Z: pitch it down by the elevation, then turn it.
            t.Rotation = Quaternion.CreateFromYawPitchRoll(bearing * MathF.PI / 180f, -elevation * MathF.PI / 180f, 0f);
            if (!sun.Has<TransformDirtyComponent>()) AddComponent(sun, new TransformDirtyComponent());
            ctx.Success($"Sun at {elevation} degrees up, bearing {bearing}.");
        });
        _console.Commands.Register("sky", "sky <high|low|off>", "Sky quality.", ctx =>
        {
            if (ctx.Args.Length > 0)
            {
                if (!Enum.TryParse(ctx.Args[0], true, out SkyQuality quality) || !Enum.IsDefined(quality))
                {
                    ctx.Error("Usage: sky <high|low|off>");
                    return;
                }
                _atmosphere.Quality = quality;
            }
            ctx.Print($"Sky: {_atmosphere.Quality}.");
        });
    }

    public override void Update(float deltaTime)
    {
        _atmosphere.View = null;
        Vector3 camera = RenderFrameContext.CameraPosition;
        Entity planet = _air.NearestPlanet(camera.ToDouble(), out var centre);
        if (planet == Entity.Null || !planet.Has<AtmosphereComponent>()) return;
        Entity sun = Sun();
        if (sun == Entity.Null) return;

        var light = Core.World.Get<LightComponent>(sun);
        var transform = Core.World.Get<TransformComponent>(sun);
        Vector3 toSun = -Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, transform.WorldMatrix.ToFloat()));
        var optics = AtmosphereOptics.Of(Core.World.Get<PlanetComponent>(planet), Core.World.Get<AtmosphereComponent>(planet));
        // The lighting pass shades a diffuse surface as albedo * light, so the light's irradiance is pi times that.
        Vector3 sunLight = light.Color * light.Intensity * MathF.PI;
        _atmosphere.View = new SkyView(optics, centre.ToFloat(), (camera.ToDouble() - centre).ToFloat(), toSun, sunLight);
    }

    private Entity Sun()
    {
        Entity sun = Entity.Null;
        Core.World.Query(in Lights, (Entity e, ref LightComponent light, ref TransformComponent _) =>
        {
            if (sun == Entity.Null && light.LightType == LightType.Directional) sun = e;
        });
        return sun;
    }
}
