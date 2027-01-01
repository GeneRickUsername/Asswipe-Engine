using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Ground;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Systems.Space;
using Asswipe.Client.Services;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Planet;

/// <summary>
/// Tells <see cref="AtmospherePass"/> what sky to draw: the air of the planet nearest the camera, lit by the first
/// directional light. Also the <c>sun</c>, <c>time</c> and <c>sky</c> console commands.
/// </summary>
public sealed partial class SkySystem : EntitySystem
{
    [Dependency] private AtmospherePass _atmosphere = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private GroundSystem _ground = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpinSystem _spins = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private SolarSystemSystem _solar = default!;
    [Dependency] private StarSkySystem _stars = default!;
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    private static readonly QueryDescription Lights = new QueryDescription().WithAll<LightComponent, TransformComponent>();
    private readonly Dictionary<Entity, (int Count, PlanetSpomBaker.SpomBiome[] Biomes)> _spomBiomeCache = new();

    /// <summary>What is in the sky this frame, besides stars, when the map says where in space it lies.</summary>
    public List<SkySight> Seen { get; private set; } = [];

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
            if (_solar.Place(Camera) is var place && place != Entity.Null) RemoveComponent<SkyPlaceComponent>(place); // it no longer follows the time
            ref var t = ref Core.World.Get<TransformComponent>(sun);
            // A light shines along -Z: pitch it down by the elevation, then turn it.
            t.Rotation = Quaternion.CreateFromYawPitchRoll(bearing * MathF.PI / 180f, -elevation * MathF.PI / 180f, 0f);
            if (!sun.Has<TransformDirtyComponent>()) AddComponent(sun, new TransformDirtyComponent());
            ctx.Success($"Sun at {elevation} degrees up, bearing {bearing}.");
        });
        _console.Commands.Register("time", "time [hours] [speed]", "The time in the sky, and how many times faster than real it goes.", ctx =>
        {
            var place = _solar.Place(Camera);
            if (place == Entity.Null) { ctx.Error("The sky here doesn't move."); return; }
            ref var at = ref place.Get<SkyPlaceComponent>();
            double time = _solar.TimeOf(at);
            if (ctx.Args.Length > 0)
            {
                if (_network.IsConnected) { ctx.Error("This only works in single player."); return; }
                double speed = at.Speed;
                if (!double.TryParse(ctx.Args[0], CultureInfo.InvariantCulture, out double hours) || !double.IsFinite(hours)
                    || ctx.Args.Length > 1 && (!double.TryParse(ctx.Args[1], CultureInfo.InvariantCulture, out speed) || !double.IsFinite(speed)))
                {
                    ctx.Error("Usage: time [hours] [speed]");
                    return;
                }
                at.Speed = speed;
                _solar.SetTime(ref at, time = hours * 3600.0);
            }
            ctx.Print(string.Create(CultureInfo.InvariantCulture, $"{time / 3600.0:0.00} hours, going {at.Speed:0.##} times as fast as real time."));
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
        _atmosphere.Spom = null;
        LookUp();
        var camera = RenderFrameContext.Eye;
        int here = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(camera), slot = here;
        Entity planet = _air.NearestPlanet(camera, out var centre, slot);
        // A ship is in the air of whatever it flies through.
        var inward = SpacePose.Same;
        while (planet == Entity.Null && _ships.Around(slot) is >= 0 and var around)
        {
            slot = around;
            if (!_ships.Between(slot, here, out inward)) return;
            planet = _air.NearestPlanet(inward.Back.Of(camera), out centre, slot);
        }
        centre = inward.Of(centre);
        if (planet == Entity.Null) return;
        Entity sun = Sun();
        if (sun == Entity.Null) return;

        var light = Core.World.Get<LightComponent>(sun);
        var transform = Core.World.Get<TransformComponent>(sun);
        Vector3 toSun = -Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, transform.WorldMatrix.ToFloat()));
        // Lights point the way they do in their own space.
        if (_spaces.SlotOf(sun) is var lit && lit != here && _ships.Between(lit, here, out var turned)) toSun = Vector3.Transform(toSun, turned.TurnFloat);
        // The lighting pass shades a diffuse surface as albedo * light, so the light's irradiance is pi times that.
        Vector3 sunLight = light.Color * light.Intensity * MathF.PI;

        var pComp = Core.World.Get<PlanetComponent>(planet);
        var pGround = _ground.Soon(pComp);
        if (pGround != null)
        {
            var pFrame = GroundSystem.FrameOf(Core.World.Get<TransformComponent>(planet));
            Quaternion pTurn = Quaternion.Normalize(inward.TurnFloat * pFrame.TurnFloat);
            _atmosphere.Spom = new PlanetSpomView(
                pGround,
                pComp.MaxElevationInMeters,
                GetSpomBiomes(planet, pComp),
                (camera - centre).ToFloat(),
                pTurn,
                toSun,
                sunLight);
        }

        if (!planet.Has<AtmosphereComponent>()) return;
        var optics = AtmosphereOptics.Of(pComp, Core.World.Get<AtmosphereComponent>(planet), pGround);
        _atmosphere.View = new SkyView(optics, centre.ToFloat(), (camera - centre).ToFloat(), toSun, sunLight);
    }

    private PlanetSpomBaker.SpomBiome[] GetSpomBiomes(Entity planet, in PlanetComponent settings)
    {
        int count = settings.BiomeList.Count;
        if (_spomBiomeCache.TryGetValue(planet, out var cached) && cached.Count == count)
            return cached.Biomes;
        var arr = new PlanetSpomBaker.SpomBiome[count];
        for (int i = 0; i < count; i++)
        {
            var b = Proto.Index(settings.BiomeList[i]);
            arr[i] = new PlanetSpomBaker.SpomBiome(
                new Vector3(b.Color.X, b.Color.Y, b.Color.Z),
                new Vector3(b.ColorB.X, b.ColorB.Y, b.ColorB.Z),
                new Vector3(b.ColorC.X, b.ColorC.Y, b.ColorC.Z),
                b.Precipitation,
                Math.Clamp((b.Temperature + 150f) / 300f, 0f, 1f),
                b.Ground == GroundLayer.Snow,
                b.Ground == GroundLayer.LeafLitter);
        }
        _spomBiomeCache[planet] = (count, arr);
        return arr;
    }

    /// <summary>The stars, which are there on every map. Also the planets and the sun, and the sunlight turned to where that is, when the map
    /// says where in space it lies.</summary>
    private void LookUp()
    {
        Seen = [];
        _atmosphere.Space = null;
        // A ship is under the sky of the space it flies in, and turns beneath it.
        int slot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(Camera), under = slot;
        int outer = slot;
        while (_ships.Around(outer) is >= 0 and var further) outer = further;
        while (_solar.PlaceOf(under) == Entity.Null && _ships.Around(under) is >= 0 and var around) under = around;
        var place = _solar.PlaceOf(under);
        if (place == Entity.Null) under = outer;
        if (!_ships.Between(under, slot, out var pose)) return;
        // One that spins stands still for itself, and its sky goes round.
        var spun = Quaternion.Conjugate(_spins.TurnOf(under));
        var turn = Quaternion.Normalize(pose.TurnFloat * spun);
        if (place == Entity.Null)
        {
            if (_stars.Sky is { } stars) _atmosphere.Space = new SpaceView([], Quaternion.Normalize(Quaternion.Conjugate(stars.Turned) * Quaternion.Conjugate(turn)), Vector3.Zero, stars.Look.Bright, stars.Look.Glint);
            return;
        }
        var at = place.Get<SkyPlaceComponent>();
        double time = _solar.TimeOf(at);
        if (RenderFrameContext.MapEditorView && _solar.Find(at) is { } system &&
            _bodies.TryChartFrame(0, system, out int home, out var frame))
        {
            var toMap = frame.Turn * Silk.NET.Maths.Quaternion<double>.Conjugate(system.Turned(home, time));
            var middle = frame.Middle - RenderFrameContext.Eye;
            Seen = _solar.SeenFrom(system, home, time, toMap, middle, middle.Length <= system.Bodies[home].Radius * 1000.0);
        }
        else Seen = _solar.Seen(at, time);
        if (Seen.Count == 0) return;
        Entity light = Sun();
        bool own = light != Entity.Null && _spaces.SlotOf(light) == slot;
        int star = Seen.FindIndex(s => s.Body.Star);
        Vector3 sunLight = light == Entity.Null ? Vector3.Zero : light.Get<LightComponent>().Color * light.Get<LightComponent>().Intensity * MathF.PI;
        _atmosphere.Space = new SpaceView(turn.IsIdentity ? Seen : Seen.Select(s => s with { Direction = Vector3.Transform(s.Direction, turn), Turned = Quaternion.Normalize(turn * s.Turned) }).ToList(),
            Quaternion.Normalize(_solar.Stars(at, time) * Quaternion.Conjugate(turn)), sunLight, at.Stars, at.Glint);
        if (light == Entity.Null || star < 0) return;
        // The first light is the first star's, the second the second's, and so on.
        var burning = Seen.Where(s => s.Body.Star).ToList();
        var lights = SunsBeside(light);
        for (int i = 0; i < Math.Min(burning.Count, lights.Count); i++)
        {
            ref var t = ref lights[i].Get<TransformComponent>();
            t.Rotation = QuaternionExtensions.CreateFromTwoVectors(-Vector3.UnitZ, -Vector3.Transform(burning[i].Direction, own ? turn : spun));
            t.WorldMatrix = t.LocalMatrix;
            if (!lights[i].Has<TransformDirtyComponent>()) AddComponent(lights[i], new TransformDirtyComponent());
        }
    }

    /// <summary>All suns of the space a sun is in, that one first and the others as the map lists them.</summary>
    private List<Entity> SunsBeside(Entity first)
    {
        int slot = _spaces.SlotOf(first);
        var suns = new List<Entity>();
        Core.World.Query(in Lights, (Entity e, ref LightComponent light, ref TransformComponent _) =>
        {
            if (e != first && light.LightType == LightType.Directional && _spaces.SlotOf(e) == slot) suns.Add(e);
        });
        suns.Sort((a, b) => ListedAt(a).CompareTo(ListedAt(b)));
        suns.Insert(0, first);
        return suns;
    }

    private static int ListedAt(Entity e) => e.Has<MapEntityComponent>() ? e.Get<MapEntityComponent>().Uid : int.MaxValue;

    private static Silk.NET.Maths.Vector3D<double> Camera => RenderFrameContext.Eye;

    private Entity Sun()
    {
        Entity sun = Entity.Null;
        // A ship without a sun of its own has the one outside.
        for (int slot = RenderFrameContext.MapEditorView ? 0 : _spaces.SlotAt(Camera); sun == Entity.Null && slot >= 0; slot = _ships.Around(slot))
            Core.World.Query(in Lights, (Entity e, ref LightComponent light, ref TransformComponent _) =>
            {
                if (light.LightType == LightType.Directional && _spaces.SlotOf(e) == slot && (sun == Entity.Null || ListedAt(e) < ListedAt(sun))) sun = e;
            });
        return sun;
    }
}
