using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Wormholes;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Wormholes;

/// <summary>
/// Knows the wormholes that are open, and takes whoever walks into a mouth to the other side (<see cref="Wormhole.Takes"/>), so that
/// people on level ground stay upright. Client and server do the same with the same numbers. Runs right after everyone has moved.
/// </summary>
public sealed class WormholeSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;

    private static readonly QueryDescription Mouths = new QueryDescription().WithAll<WormholeMouthComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly List<Wormhole> _open = [];
    private readonly List<(Entity Who, Wormhole Hole)> _crossing = [];
    private WormholeRulesPrototype? _rules;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -69;

    public WormholeRulesPrototype Rules => _rules ??= Proto.TryIndex<WormholeRulesPrototype>(WormholeRulesPrototype.DefaultId) ?? new WormholeRulesPrototype();

    /// <summary>Every open wormhole, once from each side.</summary>
    public IReadOnlyList<Wormhole> Open => _open;

    public override void Update(float deltaTime)
    {
        Look();
        if (_open.Count == 0) return;
        _crossing.Clear();
        Core.World.Query(in Bodies, (Entity e, ref TransformComponent transform) =>
        {
            // The server moves the others.
            if (!Core.IsServer && e.Has<ReplicatedTag>() && !e.Has<PredictedLocallyComponent>()) return;
            foreach (var hole in _open)
                if (hole.Takes(transform.Position)) { _crossing.Add((e, hole)); return; }
        });
        foreach (var (who, hole) in _crossing) _spaces.Cross(who, hole.Carry(who.Get<TransformComponent>().Position, out var turn), turn);
    }

    /// <summary>Finds the mouths there are.</summary>
    public void Look()
    {
        _open.Clear();
        Core.World.Query(in Mouths, (ref WormholeMouthComponent mouth) => Add(mouth.Hole()));
        // A player may only have heard of one of the two machines.
        for (int i = 0, count = _open.Count; i < count; i++) Add(_open[i].Back);
    }

    private void Add(in Wormhole hole)
    {
        if (!(hole.Radius > 0.0)) return;
        foreach (var other in _open) if (other.Near.Center == hole.Near.Center) return;
        _open.Add(hole);
    }

    /// <summary>The straight pieces of a line that goes through every mouth in its way.</summary>
    public List<LinePiece> Along(in Vector3D<double> origin, Vector3 direction, float length) => Wormhole.Along(_open, origin, direction, length, Rules.ShotCrossings);

    /// <summary>Where someone stands, seen from the side of a mouth that is nearest to <paramref name="reference"/>: someone who has just gone
    /// through for one of client and server, and not yet for the other, is still in almost the same place.</summary>
    public Vector3D<double> SameSide(in Vector3D<double> point, in Vector3D<double> reference)
    {
        var best = point;
        double nearest = (point - reference).LengthSquared;
        foreach (var hole in _open)
        {
            if ((point - hole.Near.Center).LengthSquared > hole.Radius * hole.Radius * 4.0) continue;
            var across = hole.Carry(point, out _);
            double distance = (across - reference).LengthSquared;
            if (distance < nearest) (best, nearest) = (across, distance);
        }
        return best;
    }
}
