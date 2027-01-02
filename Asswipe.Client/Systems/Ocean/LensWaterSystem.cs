using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ocean;

/// <summary>Knows the sea the camera is at: whether it is under water, what the water does to light there, and when to make the lens wet.</summary>
public sealed class LensWaterSystem : EntitySystem
{
    [Dependency] private OceanDrawSystem _ocean = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private BounceLightSystem _light = default!;
    [Dependency] private PictureEffectsPass _effects = default!;
    [Dependency] private BounceLightPass _bounce = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;

    private Vector3D<double> _last;

    public WetLens Lens { get; } = new();
    /// <summary>How high the camera is over the water (m), 1e6 without a sea.</summary>
    public float Over { get; private set; }

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>After OceanDrawSystem and before VulkanRenderSystem.</summary>
    public override int Order => -13;

    public override void Update(float deltaTime)
    {
        var rules = Proto.TryIndex<PictureEffectsPrototype>(PictureEffectsPrototype.DefaultId) ?? new PictureEffectsPrototype();
        var eye = RenderFrameContext.Eye;
        var (water, light, clear) = (LensWater.None, default(SeaLight), Entity.Null);
        if (!(RenderFrameContext.MapEditorView && _spaces.Map.Several) && SeaFrom(eye) is { } sea && _ocean.Drawn(sea.Planet))
        {
            var ocean = sea.Planet.Get<OceanComponent>();
            var murk = MurkOf(ocean, sea.Up);
            water = new LensWater(new Vector4(murk, ocean.Murk), new Vector4(ocean.Absorbs, 0f), new Vector4(sea.Up, sea.Over), default, default, default);
            // Whole waves going over the camera mustn't make the sea round it deeper.
            float still = _sea.SeenFrom(eye, false)?.Over ?? sea.Over;
            var pComp = sea.Planet.Get<PlanetComponent>();
            double localSeaRadius = SeaSystem.Level(pComp, _ground.Soon(pComp));
            light = new SeaLight(new Vector4(eye.ToFloat(), (float)localSeaRadius), new Vector4(sea.Up, still), new Vector4(ocean.Absorbs, ocean.Murk), new Vector4(murk, 0f));
            clear = sea.Planet;
        }
        (_bounce.Sea, _ocean.Clear) = (light, clear);
        Over = water.Up.W;
        Lens.Step(deltaTime, Over, (eye - _last).Length, rules.LensDries, LensDrops.Across(_gravity.At(eye), RenderFrameContext.CameraRight, RenderFrameContext.CameraUp), RenderFrameContext.CameraAspect);
        _last = eye;
        var drops = Lens.Drops;
        _effects.Water = water with
        {
            Absorbs = water.Absorbs with { W = Lens.Wet }, Drops = new Vector4(drops.Sheet, rules.DropsBend, rules.DropsAcross, drops.Ran),
            Runs = new Vector4(drops.Way, 0f, 0f), Running = drops.At
        };
    }

    /// <summary>The sea the camera is at, also from aboard something. A closed room of a ship under water stays dry.</summary>
    private SeaPoint? SeaFrom(in Vector3D<double> eye) =>
        _sea.SeenFrom(eye, true) is { } sea && !(sea.Over < 0f && _ships.Around(_spaces.SlotAt(eye)) >= 0 && _sea.Dry(eye)) ? sea : null;

    private Vector3 MurkOf(in OceanComponent ocean, Vector3 up) => _atmosphere.View is { } air
        ? SeaLight.MurkOf(ocean, _light.Sky, air.SunLight / MathF.PI, Vector3.Dot(air.SunDirection, up))
        : SeaLight.MurkOf(ocean, _light.Sky, Vector3.One, 1f);
}
