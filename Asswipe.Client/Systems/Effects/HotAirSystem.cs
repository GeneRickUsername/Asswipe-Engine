using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Effects;

/// <summary>Gathers the hot air near the camera, that of <see cref="HotAirComponent"/>s and what shots leave, for the picture to shimmer behind it.</summary>
public sealed class HotAirSystem : EntitySystem
{
    [Dependency] private PictureEffectsPass _effects = default!;
    [Dependency] private GraphicsSettingsSystem _settings = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    private const float Furthest = 60f, FromMuzzle = 0.4f;
    private static readonly QueryDescription Sources = new QueryDescription().WithAll<HotAirComponent, TransformComponent>();

    private record struct Puff(Vector3D<double> At, float Age);

    private readonly List<Puff> _puffs = [];
    private readonly List<(float Away, HotAir Air)> _found = [];

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    public override int Order => -3;

    [Event]
    public void OnShot(ref FirearmTriggerEvent ev)
    {
        if (ev.Result == TriggerResult.Fired && !Core.IsServer) _puffs.Add(new Puff(ev.Origin + (ev.Direction * FromMuzzle).ToDouble(), 0f));
    }

    public override void Update(float deltaTime)
    {
        _effects.HotAirs.Clear();
        _found.Clear();
        var rules = Proto.TryIndex<PictureEffectsPrototype>(PictureEffectsPrototype.DefaultId) ?? new PictureEffectsPrototype();
        for (int i = 0; i < _puffs.Count; i++) _puffs[i] = _puffs[i] with { Age = _puffs[i].Age + deltaTime };
        _puffs.RemoveAll(p => p.Age >= rules.ShotHeatTime);
        if (!_settings.Current.HeatHaze) return;

        Vector3 eye = RenderFrameContext.CameraPosition;
        int space = _spaces.SlotAt(eye.ToDouble());
        void Add(Vector3 at, Vector3 rise, float radius, float strength)
        {
            float away = Vector3.Distance(at, eye);
            if (away < Furthest && strength > 0f && radius > 0f) _found.Add((away, new HotAir(new Vector4(at, radius), new Vector4(rise, strength * (1f - away / Furthest)))));
        }
        Core.World.Query(in Sources, (Entity e, ref HotAirComponent hot, ref TransformComponent t) =>
        {
            if (_spaces.SlotOf(e) != space) return;
            var world = t.WorldMatrix.ToFloat();
            Add(world.Translation, Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, world)) * MathF.Max(hot.Rise, 0.01f), hot.Radius, hot.Strength);
        });
        foreach (var puff in _puffs)
        {
            float share = puff.Age / rules.ShotHeatTime;
            Add(puff.At.ToFloat(), RenderFrameContext.CameraUp * rules.ShotHeatRise, rules.ShotHeatRadius * (1f + share), rules.ShotHeat * (1f - share));
        }
        _found.Sort((a, b) => a.Away.CompareTo(b.Away));
        _effects.HotAirs.AddRange(_found.Take(PictureEffectsPass.MostHotAirs).Select(f => f.Air));
    }
}
