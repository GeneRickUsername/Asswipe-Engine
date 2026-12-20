using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Whether a character can fight right now: reads its ragdoll, hit reaction, movement mode and daze, and measures the posed
/// head height and trunk tilt on the rig. Tuned by the rig's <see cref="CombatPostureConfigComponent"/>.
/// </summary>
public sealed class CombatPostureSystem : EntitySystem
{
    private readonly Dictionary<string, Entity> _uprightBones = new(StringComparer.Ordinal);

    public static CombatPostureConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<CombatPostureConfigComponent>() ? e.Get<CombatPostureConfigComponent>() : new CombatPostureConfigComponent();

    public bool Disabled(Entity e) =>
        (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp)
        || (e.Has<HitReactionComponent>() && (e.Get<HitReactionComponent>().KnockedDown || e.Get<HitReactionComponent>().Dead))
        || e.Has<DeadComponent>();

    /// <summary>
    /// Whether a character is up on its feet and fighting: not getting up off the floor, not staggering, not low (prone,
    /// crawling), and its posed head high and trunk upright. A body sitting up, rolling over or pushing itself off the floor
    /// can't throw a blow, whatever its action state says.
    /// </summary>
    public bool CanStrike(Entity e)
    {
        var cfg = Config(e);
        if (e.Has<CombatMovementComponent>())
        {
            ref readonly var m = ref e.Get<CombatMovementComponent>();
            if (m.GettingUp || m.Mode == MovementMode.Disabled || m.Woozy > cfg.MaxWoozy) return false;
        }
        if (e.Has<HitReactionComponent>())
        {
            ref readonly var hr = ref e.Get<HitReactionComponent>();
            if (hr.KnockedDown || hr.Stumbling || hr.RightingTime > 0f || hr.Dying) return false;
        }
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>() is { } r
            && (r.Mode is RagdollMode.Active or RagdollMode.Limp || (r.Mode == RagdollMode.Animated && r.PhysicsWeight > cfg.MaxRagdollPhysicsWeight)))
            return false;
        if (!e.Has<TransformComponent>()) return true;
        _uprightBones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(e, _uprightBones);
        var t = e.Get<TransformComponent>();
        Vector3 up = CombatRules.Up(t);
        if (_uprightBones.TryGetValue(cfg.HeadBone, out var head) && SkeletonHierarchy.IsAlive(head))
        {
            float h = Vector3.Dot((SkeletonHierarchy.ComputeWorldMatrix(head).GetTranslation() - t.Position).ToFloat(), up);
            if (float.IsFinite(h) && h < cfg.StrikeMinHeadHeight) return false;
        }
        if (_uprightBones.TryGetValue(cfg.HipsBone, out var hips) && _uprightBones.TryGetValue(cfg.ChestBone, out var chest)
            && SkeletonHierarchy.IsAlive(hips) && SkeletonHierarchy.IsAlive(chest))
        {
            Vector3 trunk = (SkeletonHierarchy.ComputeWorldMatrix(chest).GetTranslation() - SkeletonHierarchy.ComputeWorldMatrix(hips).GetTranslation()).ToFloat();
            if (trunk.LengthSquared() > 1e-6f && Vector3.Dot(Vector3.Normalize(trunk), up) < MathF.Cos(cfg.StrikeMaxTrunkTilt * MathF.PI / 180f)) return false;
        }
        return true;
    }
}
