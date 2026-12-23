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
            var fitted = part.Get<MachineIndicatorComponent>();
            host = fitted.Machine;
            if (host == Entity.Null || !SkeletonHierarchy.IsAlive(host) || !host.Has<MachineIndicatorStateComponent>()) return null;
            var levels = host.Get<MachineIndicatorStateComponent>().Levels;
            if (fitted.Net.Length == 0 || fitted.Index < 0 || fitted.Index >= levels.Count || levels[fitted.Index] < fitted.Threshold) return null;
        }
        return host.Has<TransformComponent>() && Decides(host) ? host : null;
    }

    private void Hold((Entity Host, WormholePartComponent Part) a, (Entity Host, WormholePartComponent Part) b, float deltaTime)
    {
        var hole = new Wormhole(End(a.Host, a.Part), End(b.Host, b.Part), MathF.Max(Rules.Smallest, MathF.Min(a.Part.Radius, b.Part.Radius)));
        // Once open, a mouth stays when its machine does.
        if (!Same(a.Host, hole) || !Same(b.Host, hole.Back))
        {
            float wait = _waiting.GetValueOrDefault(a.Host) - deltaTime;
            _waiting[a.Host] = wait;
            if (wait > 0f) return;
            _waiting[a.Host] = Rules.Retry;
            if ((hole.Near.Center - hole.Far.Center).Length < hole.Radius * 2.0 || !Clear(hole.Near, hole.Radius) || !Clear(hole.Far, hole.Radius)) return;
            Set(a.Host, hole);
            Set(b.Host, hole.Back);
            _waiting.Remove(a.Host);
        }
        _held.Add(a.Host);
        _held.Add(b.Host);
    }

    private static WormholeEnd End(Entity host, in WormholePartComponent part)
    {
        var at = host.Get<TransformComponent>();
        return new WormholeEnd(at.Position + Vector3.Transform(part.Offset, at.Rotation).ToDouble(), at.Rotation);
    }

    private static bool Same(Entity host, in Wormhole hole) => host.Has<WormholeMouthComponent>() && host.Get<WormholeMouthComponent>().Hole() == hole;

    private void Set(Entity host, in Wormhole hole)
    {
        var mouth = new WormholeMouthComponent(hole);
        if (!host.Has<WormholeMouthComponent>()) { AddComponent(host, mouth); return; }
        host.Set(mouth);
        DirtyReliable<WormholeMouthComponent>(host);
    }

    /// <summary>No wall and no one inside.</summary>
    private bool Clear(in WormholeEnd end, double radius)
    {
        var middle = end.Center;
        bool someone = false;
        Core.World.Query(in Bodies, (ref TransformComponent at) => someone |= (at.Position - middle).LengthSquared < radius * radius);
        if (someone || Core.WorldQuery is not { } world) return !someone;
        Vector3 up = Vector3.Transform(Vector3.UnitY, end.Facing);
        Vector3 from = middle.ToFloat() + up * Rules.LookHeight;
        if (world.RaycastWorld(from, up, (float)radius - Rules.LookHeight, out _)) return false;
        float side = MathF.Sqrt((float)(radius * radius) - Rules.LookHeight * Rules.LookHeight);
        for (int i = 0; i < Rules.LookDirections; i++)
        {
            float angle = MathF.Tau * i / Rules.LookDirections;
            var way = Vector3.Transform(new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)), end.Facing);
            if (world.RaycastWorld(from, way, side, out _)) return false;
        }
        return true;
    }
}
