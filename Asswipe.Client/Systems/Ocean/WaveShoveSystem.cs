using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Ocean;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Ocean;

/// <summary>Lets the waves push whoever stands in them, and take them off their feet when they are strong enough. From then on the ragdoll floats
/// (<see cref="Asswipe.Systems.Physics.BuoyancySystem"/>) until it gets up.</summary>
public sealed class WaveShoveSystem : EntitySystem
{
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private HitReactionSystem _reactions = default!;

    private static readonly QueryDescription Standing = new QueryDescription().WithAll<CombatMovementComponent, RagdollComponent, TransformComponent>();

    /// <summary>Seconds until a wave may knock someone over again, who was knocked over before.</summary>
    private readonly Dictionary<Entity, float> _safe = new();
    private readonly List<Entity> _tipped = [];

    /// <summary>How many were knocked over, and the strongest shove there was, 1 being enough for that.</summary>
    public int Knocked { get; private set; }
    public float Strongest { get; private set; }

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    /// <summary>After HitReactionSystem.</summary>
    public override int Order => -54;

    public override void Update(float deltaTime)
    {
        if (!_sea.Any || deltaTime <= 0f) return;
        var rules = Proto.TryIndex<BuoyancyRulesPrototype>(BuoyancyRulesPrototype.DefaultId) ?? new BuoyancyRulesPrototype();
        _tipped.Clear();
        Core.World.Query(in Standing, (Entity e, ref CombatMovementComponent move, ref RagdollComponent ragdoll, ref TransformComponent transform) =>
        {
            // Everyone looks after their own body.
            if (ragdoll.Mode != RagdollMode.Animated || !move.Grounded || e.Has<NetworkIdComponent>() && !e.Has<PredictedLocallyComponent>()) return;
            bool waves = (transform.Position - _ships.SameSide(RenderFrameContext.Eye, transform.Position)).LengthSquared < rules.WaveReach * rules.WaveReach;
            if (!waves || _sea.Into(transform.Position, true) is not { Over: < 0f } sea) return;
            if (_safe.TryGetValue(e, out float left)) _safe[e] = left - deltaTime;
            Vector3 Level(Vector3 v) => v - sea.Up * Vector3.Dot(v, sea.Up);
            Vector3 water = Level(sea.Speed - move.Velocity);
            var (push, tips) = Buoyancy.Shove(rules, -sea.Over, Level(sea.Speed), water, _gravity.At(transform.Position).Length() * TurningFrame.Gravity, move.Mass > 0f ? move.Mass : 80f);
            // Never faster than the water itself goes.
            Vector3 faster = push * deltaTime;
            move.PendingHitVelocity += faster.LengthSquared() > water.LengthSquared() ? water : faster;
            Strongest = MathF.Max(Strongest, tips);
            if (tips >= 1f && left <= 0f) _tipped.Add(e);
        });
        foreach (var body in _tipped)
        {
            if (!_reactions.KnockDown(body, rules.KnockedMuscle)) continue;
            _safe[body] = rules.KnockRest;
            Knocked++;
        }
        foreach (var gone in _safe.Keys.Where(e => !Core.World.IsAlive(e)).ToList()) _safe.Remove(gone);
    }
}
