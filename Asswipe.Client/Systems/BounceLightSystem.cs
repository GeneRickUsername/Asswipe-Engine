using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.Wormholes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Graphics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems;

/// <summary>
/// Tells <see cref="BounceLightPass"/> which spaces are in sight, what light comes from the sky, and where a light, a wall or the ground
/// changed, so that the bounced light there is traced again.
/// </summary>
public sealed class BounceLightSystem : EntitySystem
{
    [Dependency] private BounceLightPass _pass = default!;
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private GroundDrawSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private PlaceLightSystem _light = default!;
    [Dependency] private WormholePass _wormhole = default!;

    private static readonly QueryDescription Lamps = new QueryDescription().WithAll<LightComponent, TransformComponent>();

    /// <summary>What is in the doorway of a ship still belongs to it (m).</summary>
    private const float Doorstep = 0.25f;

    private readonly List<ProbeSight> _sights = [];
    private readonly List<int> _known = [];
    private readonly List<MouthLight> _mouths = [], _seen = [];
    private readonly List<ProbeBeyond> _beyond = [];
    private List<Wormhole> _open = [];
    private LightChanges<Entity> _lights = new(1f, 1f);
    private HashSet<uint> _patches = [], _patchesBefore = [];
    private readonly GroundChanges _changes = new();
    private double _time;

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>After the lights and the sky are known, before VulkanRenderSystem draws.</summary>
    public override int Order => -5;

    public BounceLightPass Pass => _pass;
    /// <summary>The light of the sky this frame.</summary>
    public SkyLight Sky { get; private set; } = SkyLight.Plain;
    /// <summary>What nothing is known of is under that sky.</summary>
    public bool OpenSky { get; private set; }

    public override void RegisterSystem()
    {
        _pass.Use(Proto.TryIndex<BounceLightPrototype>(BounceLightPrototype.DefaultId) ?? new BounceLightPrototype());
        _lights = new(_pass.Rules.SteadyAfter, _pass.Rules.SunStep);
    }

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev)
    {
        _pass.Cache.Forget();
        _lights.Clear();
        _patchesBefore.Clear();
        _changes.Clear();
        _open.Clear();
    }

    [Event]
    public void OnBlockChanged(Entity<BlockGridComponent> ent, ref BlockChangedEvent ev)
    {
        if (ev.Before == ev.After || !ent.Owner.Has<TransformComponent>()) return;
        ref var place = ref ent.Owner.Get<TransformComponent>();
        Disturb(_spaces.SlotOf(ent.Owner), place.Position.ToFloat() + Vector3.Transform(ev.Cell.Center, place.Rotation), _pass.Rules.WallReach, gradual: false);
    }

    /// <summary>Has bounced light round a place worked out again.</summary>
    /// <returns>How much there was to look through (<see cref="ProbeCache.Disturb"/>).</returns>
    public int Disturb(int space, Vector3 at, float reach, bool gradual)
    {
        int looked = _pass.Cache.Disturb(space, at, reach, gradual);
        foreach (var hole in _open)
            if (_spaces.SlotAt(hole.Far.Center) == space && Vector3.Distance(hole.Far.Center.ToFloat(), at) < reach + _pass.Rules.MouthReach) looked += DisturbMouth(hole, gradual);
        return looked;
    }

    private int DisturbMouth(in Wormhole hole, bool gradual) => _pass.Cache.Disturb(_spaces.SlotAt(hole.Near.Center), hole.Near.Center.ToFloat(), _pass.Rules.MouthReach, gradual);

    public override void Update(float deltaTime)
    {
        _time += deltaTime;
        SpaceView? lit = _atmosphere.Space is { OnlyStars: false } space ? space : null;
        Sky = SkyLight.Of(_atmosphere.View, lit);
        OpenSky = _atmosphere.View != null || lit != null;
        int camera = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(RenderFrameContext.Eye);
        FindSights(camera);
        FindBeyond();
        FindMouths();
        LookAtLights();
        LookAtGround();
    }

    /// <summary>The ships that can be seen, the smallest first, and then what is round all of them.</summary>
    private void FindSights(int camera)
    {
        foreach (int gone in _known.Where(s => !_spaces.Map.Open.Contains(s)).ToList()) _pass.Cache.Forget(gone);
        _known.Clear();
        _known.AddRange(_spaces.Map.Open);

        _sights.Clear();
        int around = camera;
        while (_ships.Around(around) is >= 0 and var next && next != around) around = next;
        foreach (int slot in _ships.Slots.Where(s => s != around))
            if (_ships.Between(camera, slot, out var into) && _spaces.EntityOf(slot) is var ship && ship != Entity.Null && ship.Has<ShipComponent>())
            {
                var hull = ship.Get<ShipComponent>().Hull;
                Vector3 middle = _spaces.Map.Middle(slot).ToFloat();
                _sights.Add(new ProbeSight(slot, into, new ShipHull(hull.Center + middle, hull.Half + new Vector3(Doorstep))));
            }
        // The one the camera is in counts, however far others are.
        var eye = RenderFrameContext.CameraPosition.ToDouble();
        double Away(ProbeSight s) => s.Space == camera ? -1.0 : (s.Into.Of(eye) - s.Hull!.Value.Center.ToDouble()).Length;
        if (_sights.Count >= ProbeTable.Sights)
        {
            _sights.Sort((a, b) => Away(a).CompareTo(Away(b)));
            _sights.RemoveRange(ProbeTable.Sights - 1, _sights.Count - ProbeTable.Sights + 1);
        }
        _sights.Sort((a, b) => a.Hull!.Value.Volume.CompareTo(b.Hull!.Value.Volume));
        if (_ships.Between(camera, around, out var outside)) _sights.Add(new ProbeSight(around, outside, null));
        _pass.Look(_sights);
    }

    /// <summary>The sides of the mouth that is seen through this frame, or of the throat the camera is in.</summary>
    private void FindBeyond()
    {
        _beyond.Clear();
        _seen.Clear();
        if (_wormhole.Sight is { } sight)
        {
            for (int i = 0; i < sight.Views.Count; i++)
                if (sight.SideOf(i) >= ProbeSide.Beyond)
                {
                    var views = sight.Views[i];
                    // A mouth that is small in the picture doesn't need as many probes.
                    _beyond.Add(new ProbeBeyond(_spaces.SlotAt(views.From), views.From.ToFloat(), views.Sky, MathF.Min(2f * sight.Size / WormholePass.MostSize, 1f)));
                }
            _seen.Add(new MouthLight(sight.Hole, _light.At(sight.Hole.Far.Center), sight.SideOf(0)));
            _seen.Add(new MouthLight(sight.Hole.Back, _light.At(sight.Hole.Near.Center), sight.SideOf(1)));
        }
        _pass.LookThrough(_beyond);
    }

    /// <summary>The wormholes that are nearest, and those that opened or closed.</summary>
    private void FindMouths()
    {
        foreach (var hole in _open) if (!_wormholes.Open.Contains(hole)) DisturbMouth(hole, false);
        foreach (var hole in _wormholes.Open) if (!_open.Contains(hole)) DisturbMouth(hole, false);
        _open = [.. _wormholes.Open];

        var eye = RenderFrameContext.Eye;
        _mouths.Clear();
        // Where they lie from the camera's space, which may be a ship's or a car's.
        foreach (var (hole, seen) in _open.Select(h => (Hole: h, Seen: _wormholes.From(eye, h))).Where(h => h.Seen != null)
                     .OrderBy(h => (h.Seen!.Value.Near.Center - eye).LengthSquared).Take(MouthTable.Most))
            _mouths.Add(new MouthLight(seen!.Value, _light.At(hole.Far.Center), _wormhole.Sight is { Inside: false } sight && sight.Hole == hole ? ProbeSide.Beyond : ProbeSide.None));
        var rules = _wormholes.Rules;
        _pass.Bend(_mouths, _seen, new WormholeLens(rules.Bend, rules.LensFall, rules.LensRadii, rules.FadeAfter, rules.LensBehind), rules.LightRadii);
    }

    private void LookAtLights()
    {
        _lights.Begin();
        Core.World.Query(in Lamps, (Entity e, ref LightComponent light, ref TransformComponent t) =>
        {
            int own = _spaces.SlotOf(e);
            var key = Key(light, t.WorldMatrix);
            // Each in the coordinates of its own space, where it stays while a ship flies.
            if (_sights.Exists(s => s.Space == own) || _beyond.Exists(b => b.Space == own) || _mouths.Exists(m => _spaces.SlotAt(m.Hole.Far.Center) == own)) _lights.Look(e, own, key, _time);
            if (light.LightType != LightType.Directional) return;
            // The sun outside also shines on every ship, from where that is turned to.
            foreach (var sight in _sights)
                if (sight.Space != own && _ships.Inside(sight.Space, own) && _ships.Between(own, sight.Space, out var into))
                    _lights.Look(e, sight.Space, key with { Direction = new Vector4(Vector3.Transform(key.Way, into.TurnFloat), key.Range) }, _time);
        });
        _lights.End();
        foreach (var change in _lights.Changed)
            if (change.Everywhere)
            {
                _pass.Cache.DisturbAll(change.Space, change.Gradual);
                foreach (var hole in _open) if (_spaces.SlotAt(hole.Far.Center) == change.Space) DisturbMouth(hole, change.Gradual);
            }
            else Disturb(change.Space, change.At, change.Range + _pass.Rules.LampReach, change.Gradual);
    }

    private static LightKey Key(in LightComponent light, in Matrix4X4<double> world)
    {
        Vector3 way = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world.ToFloat()));
        return new LightKey(new Vector4(world.GetTranslation().ToFloat(), (float)light.LightType), new Vector4(way, light.Range), new Vector4(light.Color, light.Intensity),
            new Vector4(light.InnerConeAngle, light.OuterConeAngle, 0f, 0f));
    }

    /// <summary>Ground that is drawn finer or coarser than before throws light back from elsewhere. Hundreds of patches can come at once, so
    /// each frame takes on only some of them.</summary>
    private void LookAtGround()
    {
        _patches.Clear();
        foreach (var (planet, tree) in _ground.Trees)
        {
            var frame = GroundSystem.FrameOf(planet.Get<TransformComponent>());
            int space = _spaces.SlotOf(planet);
            foreach (var (mesh, middle, width, _) in tree.Visible)
                if (_patches.Add(mesh) && !_patchesBefore.Contains(mesh)) _changes.Add(new GroundChange(mesh, space, frame.Out(middle).ToFloat(), (float)width));
        }
        _changes.Keep(_patches);
        var eye = RenderFrameContext.CameraPosition.ToDouble();
        _changes.Work(_pass.Rules.GroundChecks, space => _sights.FindIndex(s => s.Space == space) is >= 0 and var i ? _sights[i].Into.Of(eye).ToFloat() : _beyond.FindIndex(b => b.Space == space) is >= 0 and var j ? _beyond[j].Eye : null,
            change => Disturb(change.Space, change.At, change.Reach, gradual: false));
        (_patches, _patchesBefore) = (_patchesBefore, _patches);
    }
}
