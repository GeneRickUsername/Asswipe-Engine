using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Finding the opponent a fighter is squared up against: the nearest living character in front within the scan range.
/// Tuned by the fighter's <see cref="CombatTargetConfigComponent"/> (the arc, the scan range and the down-kick range).
/// </summary>
public sealed class CombatTargetSystem : EntitySystem
{
    private readonly QueryDescription _opponents = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    public static CombatTargetConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<CombatTargetConfigComponent>() ? e.Get<CombatTargetConfigComponent>() : new CombatTargetConfigComponent();

    /// <summary>Horizontal distance to the nearest living character in front (float.MaxValue when none).</summary>
    public float NearestOpponent(Entity e, out Entity target)
    {
        target = Entity.Null;
        float best = float.MaxValue;
        var cfg = Config(e);
        var t = e.Get<TransformComponent>();
        Vector3 up = CombatRules.Up(t), facing = CombatRules.Facing(t);
        float cosArc = MathF.Cos(cfg.UnarmedTargetArc * MathF.PI / 180f);
        Entity found = Entity.Null;
        Core.World.Query(in _opponents, (Entity o, ref TransformComponent ot) =>
        {
            if (o == e || o.Has<DeadComponent>()) return;
            if (o.Has<HitReactionComponent>() && o.Get<HitReactionComponent>().Dead) return;
            Vector3 to = (CombatRules.BodyPosition(o, ot) - t.Position).ToFloat();
            to -= up * Vector3.Dot(to, up);
            float d = to.Length();
            if (d < 1e-3f || d >= best || d > cfg.ScanRange) return;
            if (Vector3.Dot(to / d, facing) < cosArc) return;
            best = d;
            found = o;
        });
        target = found;
        return best;
    }
}
