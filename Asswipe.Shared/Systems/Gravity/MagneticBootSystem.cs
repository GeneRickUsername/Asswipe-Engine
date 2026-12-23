using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Body;

namespace Asswipe.Shared.Systems.Gravity;

/// <summary>
/// Knows who wears magnetic boots, and what these hold on to. Up is then the way the hull faces under the feet, so one can walk
/// round a ship's edge.
/// </summary>
public sealed class MagneticBootSystem : EntitySystem
{
    /// <summary>Seconds between two looks at what everyone wears.</summary>
    private const float Often = 0.25f;
    /// <summary>Someone who moves off the hull faster than this (m/s) has jumped.</summary>
    private const float Off = 0.3f;
    /// <summary>From where over the feet the hull is looked for, how far under an edge, and how far back from it (m).</summary>
    private const float Above = 0.5f, Under = 0.25f, Back = 0.8f;
    /// <summary>The cosine from which on a body has come round an edge.</summary>
    private const float Round = 0.9999f;

    private static readonly QueryDescription Boots = new QueryDescription().WithAll<MagneticBootComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    private readonly Dictionary<Entity, MagneticBootComponent> _worn = new();
    private float _wait;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -91;

    public override void Update(float deltaTime)
    {
        if ((_wait -= deltaTime) > 0f) return;
        _wait = Often;
        _worn.Clear();
        if (Core.World.CountEntities(in Boots) == 0) return;
        Core.World.Query(in Bodies, (Entity e) =>
        {
            var all = new MagneticBootComponent { Pull = 0f, Reach = 0f };
            foreach (var item in WornGear.On(Core.World, e))
                if (item.Has<MagneticBootComponent>() && item.Get<MagneticBootComponent>() is var boot) all = new MagneticBootComponent { Pull = all.Pull + boot.Pull, Reach = MathF.Max(all.Reach, boot.Reach) };
            if (all.Pull > 0f) _worn[e] = all;
        });
    }

    /// <summary>What someone's boots hold on to. False when they wear none, there is nothing under their feet, or something pulls harder.</summary>
    /// <param name="pull">What pulls them besides (g), and then what the boots do.</param>
    /// <param name="held">They held on until now.</param>
    public bool Holds(Entity body, ref CombatMovementComponent move, ref TransformComponent transform, ref BodyUpComponent stands, Vector3 up, ref Vector3 pull, bool held)
    {
        if (!_worn.TryGetValue(body, out var boots) || Vector3.Dot(move.Velocity, up) > Off) { stands.Side = Vector3.Zero; return false; }
        if (stands.Side == Vector3.Zero)
        {
            var feet = transform.Position;
            if (Core.WorldQuery.RaycastWorld(feet + (up * Above).ToDouble(), -up, Above + boots.Reach, out var hull)) return Pull(hull.Normal, ref pull);
            // Over the edge: the side they walk round to is behind them.
            Vector3 way = Upright.Level(move.Velocity, up);
            if (!held || way.LengthSquared() < 1e-4f) return false;
            way = Vector3.Normalize(way);
            var from = feet + (way * boots.Reach - up * Under).ToDouble();
            if (!Core.WorldQuery.RaycastWorld(from, -way, Back, out hull)) return false;
            (stands.Edge, stands.Side) = (from - (way * hull.Distance).ToDouble(), hull.Normal);
        }
        // The feet wait there until the body has come round.
        Vector3 side = stands.Side;
        transform.Position = stands.Edge;
        move.Velocity = Vector3.Zero;
        if (Vector3.Dot(up, side) > Round) stands.Side = Vector3.Zero;
        return Pull(side, ref pull);

        bool Pull(Vector3 normal, ref Vector3 other)
        {
            if (Vector3.Dot(other, normal) > boots.Pull) return false;
            other = -normal * boots.Pull;
            return true;
        }
    }
}
