using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Wormholes;

/// <summary>
/// Opens a wormhole between two machines while both have a part of the same pair with power on it, and closes both mouths when
/// either stops. A mouth only opens where there is room for it. Runs where the machines are decided: on the server, or on a
/// client that plays alone.
/// </summary>
public sealed class WormholeMachineSystem : EntitySystem
{
    [Dependency] private WormholeSystem _wormholes = default!;

    private static readonly QueryDescription Parts = new QueryDescription().WithAll<WormholePartComponent>();
    private static readonly QueryDescription Mouths = new QueryDescription().WithAll<WormholeMouthComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly Dictionary<string, List<(Entity Host, WormholePartComponent Part)>> _pairs = new();
    private readonly HashSet<Entity> _hosts = [], _held = [];
    private readonly Dictionary<Entity, float> _waiting = new();
    private readonly List<Entity> _scratch = [];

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
        var hole = new Wormhole(End(a.Host, a.Part, raise), End(b.Host, b.Part, raise), MathF.Max(Rules.Smallest, MathF.Min(a.Part.Radius, b.Part.Radius)), raise);
        // Once open, a mouth stays when its machine does.
        if (!Same(a.Host, hole) || !Same(b.Host, hole.Back))
        {
            float wait = _waiting.GetValueOrDefault(a.Host) - deltaTime;
            _waiting[a.Host] = wait;
            if (wait > 0f) return;
            _waiting[a.Host] = Rules.Retry;
            if ((hole.Near.Center - hole.Far.Center).Length < hole.Radius * 2.0 || !Clear(hole) || !Clear(hole.Back)) return;
            Set(a.Host, hole);
            Set(b.Host, hole.Back);
            _waiting.Remove(a.Host);
        }
        _held.Add(a.Host);
        _held.Add(b.Host);
    }

    private static WormholeEnd End(Entity host, in WormholePartComponent part, float raise)
    {
        var at = host.Get<TransformComponent>();
        return new WormholeEnd(at.Position + Vector3.Transform(part.Offset + Vector3.UnitY * raise, at.Rotation).ToDouble(), at.Rotation);
    }

    private static bool Same(Entity host, in Wormhole hole) => host.Has<WormholeMouthComponent>() && host.Get<WormholeMouthComponent>().Hole() == hole;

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
        Vector3 from = end.Center.ToFloat() + up * high;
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
