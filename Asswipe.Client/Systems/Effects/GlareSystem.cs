using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Weapons;
using Asswipe.Systems;

namespace Asswipe.Client.Systems.Effects;

/// <summary>
/// Gathers the lights that shine into the lens: lamps, things that glow, lamps on machines, shots and the moon. The sun isn't one of them, it
/// blooms by itself.
/// </summary>
public sealed class GlareSystem : EntitySystem
{
    [Dependency] private PictureEffectsPass _effects = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private LightGatherSystem _lights = default!;
    [Dependency] private GraphicsSettingsSystem _settings = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    /// <summary>Weaker than this can't be seen.</summary>
    private const float Least = 0.02f;
    private const float FromMuzzle = 0.4f, FlashRadius = 0.03f;
    private static readonly Vector3 FlashColor = new(1f, 0.72f, 0.38f);
    private static readonly QueryDescription Glowing = new QueryDescription().WithAll<GlowComponent, MaterialComponent, TransformComponent>();
    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent, TransformComponent>();

    private record struct Flash(Vector3 At, float Age);

    private readonly List<Flash> _flashes = [];

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>After LightGatherSystem and SkySystem, before VulkanRenderSystem.</summary>
    public override int Order => -3;

    [Event]
    public void OnShot(ref FirearmTriggerEvent ev)
    {
        if (ev.Result == TriggerResult.Fired && !Core.IsServer) _flashes.Add(new Flash((ev.Origin + (ev.Direction * FromMuzzle).ToDouble()).ToFloat(), 0f));
    }

    /// <summary>How much of a light's glare is left at a distance.</summary>
    public static float Left(float away, float reach) => 1f / (1f + away * away / MathF.Max(reach * reach, 1e-6f));

    /// <summary>How much of a spot light's glare is seen from a direction (from the light): all in its beam, and a little from beside it.</summary>
    public static float InBeam(Vector3 way, Vector3 toward, float inner, float outer)
    {
        float most = MathF.Cos(inner), least = MathF.Cos(outer);
        return 0.05f + 0.95f * Math.Clamp((Vector3.Dot(way, toward) - least) / MathF.Max(most - least, 1e-4f), 0f, 1f);
    }

    public override void Update(float deltaTime)
    {
        _effects.Glares.Clear();
        if (_settings.Current.Bloom) Gather();
        for (int i = 0; i < _flashes.Count; i++) _flashes[i] = _flashes[i] with { Age = _flashes[i].Age + deltaTime };
        float lasts = Rules.ShotGlareTime;
        _flashes.RemoveAll(f => f.Age >= lasts);
    }

    private PictureEffectsPrototype Rules => Proto.TryIndex<PictureEffectsPrototype>(PictureEffectsPrototype.DefaultId) ?? new PictureEffectsPrototype();

    private void Gather()
    {
        var rules = Rules;
        Vector3 eye = RenderFrameContext.CameraPosition;
        int space = _spaces.SlotAt(eye.ToDouble());

        void Add(Vector3 at, float radius, Vector3 light)
        {
            float strength = MathF.Max(light.X, MathF.Max(light.Y, light.Z));
            // Behind the camera there is nothing to see. This is written so that what isn't a number is left out too.
            if (!(strength > Least) || !(Vector3.Dot(at - eye, RenderFrameContext.CameraForward) > 0f)) return;
            float kept = MathF.Min(strength, rules.GlareMost);
            _effects.Glares.Add(new Glare(new Vector4(at, radius), new Vector4(light * (kept / strength), rules.GlareSize * MathF.Sqrt(kept / rules.GlareMost))));
        }
        // Small things glare less, and not as far.
        void AddGlow(in TransformComponent t, Vector3 light)
        {
            var world = t.WorldMatrix.ToFloat();
            float radius = (Vector3.TransformNormal(Vector3.UnitX, world).Length() + Vector3.TransformNormal(Vector3.UnitY, world).Length()) * 0.25f, share = Math.Clamp(radius / 0.1f, 0.1f, 1f);
            Add(world.Translation, radius, light * share * Left(Vector3.Distance(world.Translation, eye), rules.GlareReach * share));
        }

        foreach (var (at, way, lamp) in _lights.Lamps)
        {
            float away = Vector3.Distance(at, eye);
            float beam = lamp.LightType == LightType.Spot && away > 1e-3f ? InBeam(way, (eye - at) / away, lamp.InnerConeAngle, lamp.OuterConeAngle) : 1f;
            Add(at, rules.BulbRadius, lamp.Color * lamp.Intensity * rules.Glare * beam * Left(away, rules.GlareReach));
        }
        Core.World.Query(in Glowing, (Entity e, ref GlowComponent glow, ref MaterialComponent material, ref TransformComponent t) =>
        {
            if (_spaces.SlotOf(e) == space && material.Slots is { Count: > 0 } slots) AddGlow(in t, slots[0].ColorA * glow.Strength);
        });
        Core.World.Query(in Indicators, (Entity e, ref MachineIndicatorComponent lamp, ref TransformComponent t) =>
        {
            if (lamp.Kind == IndicatorKind.Lamp && lamp.Shown == 2 && _spaces.SlotOf(e) == space) AddGlow(in t, lamp.OnColor * lamp.Glow);
        });
        foreach (var flash in _flashes) Add(flash.At, FlashRadius, FlashColor * rules.ShotGlare * (1f - flash.Age / rules.ShotGlareTime));
        AddMoons(rules, eye, Add);

        _effects.Glares.Sort((a, b) => b.Light.W.CompareTo(a.Light.W));
    }

    /// <summary>Moons and planets that look as big as a moon, by how much of them is lit, and only in a dark sky.</summary>
    private void AddMoons(PictureEffectsPrototype rules, Vector3 eye, Action<Vector3, float, Vector3> add)
    {
        const float Far = 10000f, Smallest = 0.002f, Largest = 0.05f;
        if (_atmosphere.Space is not { } sky || sky.Sights.FirstOrDefault(s => s.Body.Star) is not { Body: not null } sun) return;
        float night = _atmosphere.View is { } air ? Math.Clamp((0.05f - Vector3.Dot(Vector3.Normalize(air.Camera), sun.Direction)) / 0.2f, 0f, 1f) : 1f;
        foreach (var sight in sky.Sights)
        {
            float radius = (float)sight.Radius;
            if (sight.Body.Star || sight.Home || !(radius is > Smallest and < Largest)) continue;
            float lit = 0.5f - 0.5f * Vector3.Dot(sight.Direction, sun.Direction);
            add(eye + sight.Direction * Far, radius * Far, new Vector3(0.8f, 0.88f, 1f) * (rules.MoonGlare * lit * night));
        }
    }
}
