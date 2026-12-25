using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Wormholes;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Wormholes;

/// <summary>
/// Knows the wormholes that are open, and takes whoever walks into a mouth (<see cref="Wormhole.Takes"/>) to its throat, and from there to the other side,
/// so that people on level ground stay upright. Client and server do the same with the same numbers. Runs right after everyone has moved.
/// </summary>
public sealed class WormholeSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Mouths = new QueryDescription().WithAll<WormholeMouthComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    /// <summary>How far past the seam someone goes on (m), so that they don't jump back and forth on it.</summary>
    private const double Seam = 0.5;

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
            // Whoever sits goes where their seat goes.
            if (e.Has<SeatedComponent>()) return;
            foreach (var hole in _open)
                if (Passes(hole, transform.Position)) { _crossing.Add((e, hole)); return; }
        });
        foreach (var (who, hole) in _crossing) _spaces.Cross(who, Next(hole, who.Get<TransformComponent>().Position, out var turn), turn);
    }

    /// <summary>Whether someone there goes on to somewhere else: into the near mouth, or out of the throat by it. From its other side a
    /// wormhole looks after the other end.</summary>
    private static bool Passes(in Wormhole hole, in Vector3D<double> point) =>
        hole.Takes(point) || WormholeThroat.Holds(hole, point) && WormholeThroat.At(hole, point) is var place && (place.Depth < 0.0 || Math.Abs(place.Side) > WormholeThroat.AroundLength(hole) / 2.0 + Seam);

    private static Vector3D<double> Next(in Wormhole hole, in Vector3D<double> point, out Quaternion turn)
    {
        if (!hole.HasThroat) return hole.Carry(point, out turn);
        if (hole.Takes(point)) return WormholeThroat.Enter(hole, point, out turn);
        var place = WormholeThroat.At(hole, point);
        if (place.Depth < 0.0) return WormholeThroat.Leave(hole, point, out turn);
        turn = Quaternion.Identity;
        return Around(hole, place);
    }

    /// <summary>The same place, from the other side of the seam.</summary>
    private static Vector3D<double> Around(in Wormhole hole, in ThroatPlace place) =>
        WormholeThroat.PointAt(hole, place with { Side = place.Side - Math.Sign(place.Side) * WormholeThroat.AroundLength(hole) });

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
    public List<LinePiece> Along(in Vector3D<double> origin, Vector3 direction, float length)
    {
        // From aboard something, the mouths outside are where they lie from there.
        var holes = new List<Wormhole>(_open);
        foreach (var hole in _open)
            if (From(origin, hole) is { } seen && seen != hole) holes.Add(seen);
        return Wormhole.Along(holes, origin, direction, length, Rules.ShotCrossings);
    }

    /// <summary>The way from the space a point is in to that of a place at a wormhole: from aboard a ship or car, what is outside counts too. Null when there is none.</summary>
    public SpacePose? PoseTo(in Vector3D<double> from, in Vector3D<double> place) => _ships.Between(_spaces.SlotAt(from), _spaces.SlotAt(place), out var pose) ? pose : null;

    /// <summary>A wormhole with its near mouth where it lies from the space of a point. Null when that has nothing to do with it.</summary>
    public Wormhole? From(in Vector3D<double> point, in Wormhole hole)
    {
        if (PoseTo(point, hole.Near.Center) is not { } pose) return null;
        if (pose == SpacePose.Same) return hole;
        var back = pose.Back;
        return hole with { Near = new WormholeEnd(back.Of(hole.Near.Center), Quaternion.Normalize(back.TurnFloat * hole.Near.Facing)) };
    }

    /// <summary>The wormhole whose throat a point is in, aboard something or not, and the way from its space to the throat's.</summary>
    public Wormhole? ThroatAround(in Vector3D<double> point, out SpacePose into)
    {
        into = SpacePose.Same;
        foreach (var hole in _open)
            if (hole.HasThroat && PoseTo(point, hole.Throat) is { } pose && WormholeThroat.Holds(hole, pose.Of(point)))
            {
                into = pose;
                return hole;
            }
        return null;
    }

    /// <summary>Where someone stands, seen from the side of a mouth that is nearest to <paramref name="reference"/>: someone who has just gone
    /// through for one of client and server, and not yet for the other, is still in almost the same place.</summary>
    public Vector3D<double> SameSide(in Vector3D<double> point, in Vector3D<double> reference)
    {
        var best = point;
        double nearest = (point - reference).LengthSquared;
        void Try(in Vector3D<double> across, in Vector3D<double> to)
        {
            double distance = (across - to).LengthSquared;
            if (distance < nearest) (best, nearest) = (across, distance);
        }
        foreach (var hole in _open)
        {
            if (WormholeThroat.Holds(hole, point))
            {
                Try(WormholeThroat.Leave(hole, point, out _), reference);
                Try(Around(hole, WormholeThroat.At(hole, point)), reference);
            }
            else if ((point - hole.Near.Center).LengthSquared <= hole.Radius * hole.Radius * 4.0)
                Try(hole.HasThroat ? WormholeThroat.Enter(hole, point, out _) : hole.Carry(point, out _), reference);
        }
        return best;
    }

    /// <summary>The wormhole whose throat a point is in, from either side.</summary>
    public Wormhole? ThroatAt(in Vector3D<double> point) => WormholeThroat.Around(_open, point);

    /// <summary>Puts everyone in a throat outside, each at the end that is nearer.</summary>
    public void Clear(in Wormhole hole)
    {
        _crossing.Clear();
        var both = hole;
        Core.World.Query(in Bodies, (Entity e, ref TransformComponent transform) =>
        {
            if (WormholeThroat.Holds(both, transform.Position)) _crossing.Add((e, WormholeThroat.At(both, transform.Position).Depth * 2.0 > both.Length ? both.Back : both));
        });
        foreach (var (who, side) in _crossing)
        {
            var at = who.Get<TransformComponent>().Position;
            var place = WormholeThroat.At(side, at) with { Depth = -Seam };
            _spaces.Cross(who, WormholeThroat.Leave(side, WormholeThroat.PointAt(side, place), out var turn), turn);
        }
    }
}
