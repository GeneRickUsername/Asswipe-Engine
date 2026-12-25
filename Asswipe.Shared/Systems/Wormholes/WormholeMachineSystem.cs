using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Wormholes;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Wormholes;

/// <summary>
/// Opens a wormhole between two machines while both have a part of the same pair with power on it, and closes both mouths when
/// either stops. A mouth only opens where there is room for it. Between them lies a throat, a small space of its own that comes and goes with them. Runs where the machines are decided: on the server, or on a
/// client that plays alone.
/// </summary>
public sealed class WormholeMachineSystem : EntitySystem
{
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private WormholeCarSystem _cars = default!;
    [Dependency] private MapSystem _maps = default!;

    private const string Throat = "WormholeThroat", ThroatLight = "WormholeThroatLight";

    private static readonly QueryDescription Parts = new QueryDescription().WithAll<WormholePartComponent>();
    private static readonly QueryDescription Mouths = new QueryDescription().WithAll<WormholeMouthComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly Dictionary<string, List<(Entity Host, WormholePartComponent Part)>> _pairs = new();
    private readonly HashSet<Entity> _hosts = [], _held = [];
    private readonly Dictionary<Entity, float> _waiting = new();
    private readonly List<Entity> _scratch = [];
    private readonly List<(Wormhole Hole, List<Entity> Parts)> _throats = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 11; // after the boards

    private WormholeRulesPrototype Rules => _wormholes.Rules;

    public override void Update(float deltaTime)
    {
        _pairs.Clear();
        _hosts.Clear();
        _held.Clear();
        Core.World.Query(in Parts, (Entity e, ref WormholePartComponent part) =>
        {
            if (Working(e) is not { } host || !_hosts.Add(host)) return; // one mouth for each machine
            if (!_pairs.TryGetValue(part.Pair, out var both)) _pairs[part.Pair] = both = [];
            both.Add((host, part));
        });
        foreach (var both in _pairs.Values) if (both.Count == 2) Hold(both[0], both[1], deltaTime);

        _scratch.Clear();
        Core.World.Query(in Mouths, (Entity e) => { if (Decides(e) && !_held.Contains(e)) _scratch.Add(e); });
        foreach (var e in _scratch) RemoveComponent<WormholeMouthComponent>(e);
        for (int i = _throats.Count - 1; i >= 0; i--)
        {
            var (hole, parts) = _throats[i];
            if (_held.Any(e => e.Get<WormholeMouthComponent>().Hole() == hole)) continue;
            _wormholes.Clear(hole);
            _cars.Clear(hole);
            foreach (var e in parts) if (e.IsAlive()) DespawnEntity(e);
            _throats.RemoveAt(i);
        }
        foreach (var e in _waiting.Keys.Where(e => !_hosts.Contains(e)).ToList()) _waiting.Remove(e);
    }

    /// <summary>What a server sent is the server's to decide.</summary>
    private bool Decides(Entity e) => Core.IsServer || !e.Has<ReplicatedTag>();

    /// <summary>The machine a part is in, or the part itself when it is in none. Null while it has no power.</summary>
    private Entity? Working(Entity part)
    {
        var host = part;
        if (part.Has<MachineIndicatorComponent>())
        {
            float level = PartPower.Of(part, out host);
            if (host == Entity.Null || level < part.Get<MachineIndicatorComponent>().Threshold) return null;
        }
        return host.Has<TransformComponent>() && Decides(host) ? host : null;
    }

    private void Hold((Entity Host, WormholePartComponent Part) a, (Entity Host, WormholePartComponent Part) b, float deltaTime)
    {
        float raise = MathF.Min(a.Part.Raise, b.Part.Raise);
        var hole = new Wormhole(End(a.Host, a.Part, raise), End(b.Host, b.Part, raise), MathF.Max(Rules.Smallest, MathF.Min(a.Part.Radius, b.Part.Radius)), Raise: raise);
        // Once open, a mouth stays when its machine does.
        if (!Same(a.Host, hole) || !Same(b.Host, hole.Back))
        {
            float wait = _waiting.GetValueOrDefault(a.Host) - deltaTime;
            _waiting[a.Host] = wait;
            if (wait > 0f) return;
            _waiting[a.Host] = Rules.Retry;
            if ((hole.Near.Center - hole.Far.Center).Length < hole.Radius * 2.0 || !Clear(hole) || !Clear(hole.Back)) return;
            hole = Lead(hole, MathF.Max(a.Part.Throat, b.Part.Throat));
            Set(a.Host, hole);
            Set(b.Host, hole.Back);
            _waiting.Remove(a.Host);
        }
        _held.Add(a.Host);
        _held.Add(b.Host);
    }

    /// <summary>Makes the throat: a floor in a space of its own, and light from both ends. When every space is taken the two mouths touch.</summary>
    private Wormhole Lead(in Wormhole hole, float length)
    {
        _spaces.Look();
        if (length <= 0f || _spaces.Map.Free() is var slot && slot < 0) return hole;
        var led = hole with { Length = length, Throat = _spaces.Map.Middle(slot) };
        Vector3D<double> front = Outside(hole.Near, hole.Radius), back = Outside(hole.Far, hole.Radius);
        var floor = Proto.SpawnFromPrototype(Throat);
        if (floor == Entity.Null) return hole;
        ref var brush = ref floor.Get<MapBrushComponent>();
        brush.Size = new Vector3((float)(WormholeThroat.AroundLength(led) + WormholeThroat.Margin * 2.0), brush.Size.Y, length + (float)WormholeThroat.Margin * 2f);
        Put(floor, led.Throat - new Vector3D<double>(0, brush.Size.Y / 2f, 0));
        AddComponent(floor, new SpaceComponent { Slot = slot });
        // The throat has a pull of its own, or whoever comes from a weightless place would float off its floor.
        AddComponent(floor, new GravityBoxComponent { Size = brush.Size with { Y = Rules.ThroatPullHeight * 2f }, Strength = Rules.ThroatPull });
        AddComponent(floor, new WormholeThroatComponent { Front = front, Back = back });
        List<Entity> parts = [floor];
        foreach (double depth in (double[])[0.0, length])
        {
            var light = Proto.SpawnFromPrototype(ThroatLight);
            if (light == Entity.Null) continue;
            Put(light, WormholeThroat.PointAt(led, new ThroatPlace(0.0, Rules.ThroatLightHeight, depth)));
            parts.Add(light);
        }
        // On a server, players have to hear of it, or they would find no floor and no space there.
        foreach (var e in parts) _maps.EntitySpawned?.Invoke(e);
        _spaces.Look();
        _throats.Add((led, parts));
        return led;
    }

    private void Put(Entity e, in Vector3D<double> at)
    {
        ref var transform = ref e.Get<TransformComponent>();
        transform.Position = at;
        transform.WorldMatrix = transform.LocalMatrix;
        if (!e.Has<TransformDirtyComponent>()) AddComponent(e, new TransformDirtyComponent());
    }

    /// <summary>Right over a mouth.</summary>
    private static Vector3D<double> Outside(in WormholeEnd end, double radius) => end.Center + Vector3.Transform(Vector3.UnitY, end.Facing).ToDouble() * (radius + 1.0);

    private static WormholeEnd End(Entity host, in WormholePartComponent part, float raise)
    {
        var at = host.Get<TransformComponent>();
        return new WormholeEnd(at.Position + Vector3.Transform(part.Offset + Vector3.UnitY * raise, at.Rotation).ToDouble(), at.Rotation);
    }

    private static bool Same(Entity host, in Wormhole hole) => host.Has<WormholeMouthComponent>() && host.Get<WormholeMouthComponent>().Hole().Joins(hole);

    private void Set(Entity host, in Wormhole hole)
    {
        var mouth = new WormholeMouthComponent(hole);
        if (!host.Has<WormholeMouthComponent>()) { AddComponent(host, mouth); return; }
        host.Set(mouth);
        DirtyReliable<WormholeMouthComponent>(host);
    }

    /// <summary>No wall and no one inside the near mouth.</summary>
    private bool Clear(Wormhole hole)
    {
        var end = hole.Near;
        bool someone = false;
        Core.World.Query(in Bodies, (ref TransformComponent at) => someone |= hole.Takes(at.Position));
        if (someone || Core.WorldQuery is not { } world) return !someone;
        Vector3 up = Vector3.Transform(Vector3.UnitY, end.Facing);
        // Looked at from so high over the middle.
        float radius = (float)hole.Radius, high = Rules.LookHeight - (float)hole.Raise;
        var from = end.Center + (up * high).ToDouble();
        if (world.RaycastWorld(from, up, radius - high, out _)) return false;
        float side = MathF.Sqrt(MathF.Max(0f, radius * radius - high * high));
        for (int i = 0; i < Rules.LookDirections; i++)
        {
            float angle = MathF.Tau * i / Rules.LookDirections;
            var way = Vector3.Transform(new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)), end.Facing);
            if (world.RaycastWorld(from, way, side, out _)) return false;
        }
        return true;
    }
}
