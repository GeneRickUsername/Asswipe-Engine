using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Systems.Ground;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Ocean;

/// <summary>Knows whether the camera is under water, and makes the lens wet when it comes out.</summary>
public sealed class LensWaterSystem : EntitySystem
{
    [Dependency] private OceanDrawSystem _ocean = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private BounceLightSystem _light = default!;
    [Dependency] private PictureEffectsPass _effects = default!;

    /// <summary>Waves are looked at only when the camera is nearer to the still sea than this many times their usual height.</summary>
    private const float Near = 2f;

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
        var planet = RenderFrameContext.MapEditorView && _spaces.Map.Several ? Entity.Null : _ground.Nearest(eye, out _);
        if (planet != Entity.Null && _ocean.WavesOf(planet) is { } waves) water = In(planet, waves.Spectrum, eye);
        Over = water.Up.W;
        Lens.Step(deltaTime, Over, (eye - _last).Length, rules.LensDries);
        _last = eye;
        _effects.Water = water with { Absorbs = water.Absorbs with { W = Lens.Wet }, Drops = new Vector4(Lens.Since, rules.DropsBend, rules.DropsAcross, 0f) };
    }

    private LensWater In(Entity planet, WaveSpectrum waves, in Vector3D<double> eye)
    {
        _ground.Nearest(eye, out var frame);
        var (ocean, settings) = (planet.Get<OceanComponent>(), planet.Get<PlanetComponent>());
        var at = frame.In(eye);
        double level = OceanDrawSystem.Level(settings), far = at.Length;
        if (far < 1) return LensWater.None;
        var up = at / far;
        float over = (float)(far - level);
        if (MathF.Abs(over) < waves.SignificantHeight * Near)
        {
            float depth = (float)(level - settings.Radius - _ground.Of(settings).At(up).Height);
            // Below sea level inside a hill or a cellar there is no water.
            if (depth <= 0f) return LensWater.None;
            over -= SeaHeight.At(waves, up, level, depth, ocean.Choppiness, Core.NetworkMessageManager.Clock.Now.TotalSeconds);
        }
        else if (over < 0f && _ground.Of(settings).At(up).Height > level - settings.Radius) return LensWater.None;
        var light = _light.Sky.Radiance + _light.Sky.SunShare * ocean.MurkSun;
        // The deeper the camera, the less light comes down to it.
        var left = over < 0f ? new Vector3(MathF.Exp(over * ocean.Absorbs.X), MathF.Exp(over * ocean.Absorbs.Y), MathF.Exp(over * ocean.Absorbs.Z)) : Vector3.One;
        return new LensWater(new Vector4(ocean.MurkColor * light * left, ocean.Murk), new Vector4(ocean.Absorbs, 0f), new Vector4(frame.OutWay(up).ToFloat(), over), default);
    }
}
