using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ocean;

/// <summary>Knows whether the camera is under water, and makes the lens wet when it comes out.</summary>
public sealed class LensWaterSystem : EntitySystem
{
    [Dependency] private OceanDrawSystem _ocean = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private BounceLightSystem _light = default!;
    [Dependency] private PictureEffectsPass _effects = default!;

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
        var water = LensWater.None;
        if (!(RenderFrameContext.MapEditorView && _spaces.Map.Several) && _sea.At(eye, true) is { } sea && _ocean.Drawn(sea.Planet)) water = In(sea);
        Over = water.Up.W;
        Lens.Step(deltaTime, Over, (eye - _last).Length, rules.LensDries);
        _last = eye;
        _effects.Water = water with { Absorbs = water.Absorbs with { W = Lens.Wet }, Drops = new Vector4(Lens.Since, rules.DropsBend, rules.DropsAcross, 0f) };
    }

    private LensWater In(in SeaPoint sea)
    {
        var ocean = sea.Planet.Get<OceanComponent>();
        var light = _light.Sky.Radiance + _light.Sky.SunShare * ocean.MurkSun;
        // The deeper the camera, the less light comes down to it.
        var left = sea.Over < 0f ? new Vector3(MathF.Exp(sea.Over * ocean.Absorbs.X), MathF.Exp(sea.Over * ocean.Absorbs.Y), MathF.Exp(sea.Over * ocean.Absorbs.Z)) : Vector3.One;
        return new LensWater(new Vector4(ocean.MurkColor * light * left, ocean.Murk), new Vector4(ocean.Absorbs, 0f), new Vector4(sea.Up, sea.Over), default);
    }
}
