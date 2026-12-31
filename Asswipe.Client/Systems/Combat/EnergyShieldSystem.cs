using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Drives Halo-style body-hugging rechargeable energy shields (<see cref="EnergyShieldComponent"/>).
/// Runs at Main / -57 (immediately before <see cref="DamageSystem"/> at -56).
/// </summary>
public sealed class EnergyShieldSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -57;

    private static readonly QueryDescription Shields = new QueryDescription().WithAll<EnergyShieldComponent>();

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f || !float.IsFinite(deltaTime)) return;
        float dt = MathF.Min(deltaTime, 0.25f);

        Core.World.Query(in Shields, (ref EnergyShieldComponent shield) =>
        {
            TickShield(ref shield, dt);
        });
    }

    /// <summary>Pure deterministic shield recharge tick (unit-testable without a world).</summary>
    public static void TickShield(ref EnergyShieldComponent shield, float dt)
    {
        if (shield.CurrentShield < 0f)
        {
            shield.CurrentShield = MathF.Max(0f, shield.MaxShield);
            shield.Broken = shield.CurrentShield <= 0f;
        }

        if (shield.FlashTimer > 0f)
            shield.FlashTimer = MathF.Max(0f, shield.FlashTimer - dt);

        if (shield.MaxShield <= 0f) return;

        if (shield.RechargeTimer > 0f)
        {
            shield.RechargeTimer = MathF.Max(0f, shield.RechargeTimer - dt);
            return;
        }

        if (shield.CurrentShield < shield.MaxShield)
        {
            shield.CurrentShield = MathF.Min(shield.MaxShield, shield.CurrentShield + MathF.Max(0f, shield.RechargeRate) * dt);
            if (shield.Broken && shield.CurrentShield >= shield.MaxShield * 0.25f)
                shield.Broken = false;
        }
    }

    /// <summary>
    /// Pure Halo-style shield interception math:
    /// - Any incoming hit resets the recharge delay (suppressing fire prevents regeneration).
    /// - If shield absorbs the full hit, <paramref name="fullyAbsorbed"/> is true and no armor/flesh damage occurs.
    /// - If incoming damage exceeds remaining shield, the shield breaks (<paramref name="broke"/> = true) and the
    ///   excess overkill ratio bleeds through into <paramref name="input"/> so heavy .50 BMG / 4-gauge rounds punish light armor.
    /// </summary>
    public static void ResolveHit(
        ref EnergyShieldComponent shield,
        ref DamageInput input,
        Vector3D<double> hitPoint,
        Vector3 hitNormal,
        out float absorbed,
        out bool fullyAbsorbed,
        out bool broke)
    {
        if (shield.CurrentShield < 0f)
            shield.CurrentShield = MathF.Max(0f, shield.MaxShield);

        absorbed = 0f;
        fullyAbsorbed = false;
        broke = false;

        float incoming = MathF.Max(0f, input.BaseDamage);
        if (incoming <= 1e-4f) return;

        shield.LastHitPoint = hitPoint;
        shield.LastHitNormal = hitNormal;

        // Already broken/empty: taking another hit resets the broken recharge timer (Halo suppression rule).
        if (shield.CurrentShield <= 1e-4f)
        {
            shield.RechargeTimer = MathF.Max(shield.RechargeTimer, shield.Broken ? shield.BrokenRechargeDelay : shield.RechargeDelay);
            return;
        }

        if (incoming <= shield.CurrentShield)
        {
            shield.CurrentShield -= incoming;
            absorbed = incoming;
            fullyAbsorbed = true;
            shield.FlashTimer = 0.28f;
            if (shield.CurrentShield <= 1e-4f)
            {
                shield.CurrentShield = 0f;
                shield.Broken = true;
                shield.RechargeTimer = shield.BrokenRechargeDelay;
                shield.FlashTimer = 0.65f;
                broke = true;
            }
            else
            {
                shield.RechargeTimer = shield.RechargeDelay;
            }
            return;
        }

        // Overkill bleedthrough: shield breaks and remaining damage fraction continues into armor & body.
        absorbed = shield.CurrentShield;
        float bleedRatio = Math.Clamp((incoming - shield.CurrentShield) / incoming, 0f, 1f);
        shield.CurrentShield = 0f;
        shield.Broken = true;
        shield.RechargeTimer = shield.BrokenRechargeDelay;
        shield.FlashTimer = 0.7f;
        broke = true;

        input.BaseDamage *= bleedRatio;
        input.VelocityMps *= MathF.Sqrt(bleedRatio);
    }

    /// <summary>
    /// World-level entry point called by <see cref="DamageSystem.ApplyHit"/> right after hit detection on the character's
    /// real body colliders (body-hugging Halo shield).
    /// </summary>
    public bool TryInterceptHit(
        Entity target,
        ref DamageInput input,
        Vector3D<double> hitPoint,
        Vector3 hitNormal,
        out bool fullyAbsorbed,
        out bool broke)
    {
        fullyAbsorbed = false;
        broke = false;
        if (!SkeletonHierarchy.IsAlive(target) || !target.Has<EnergyShieldComponent>()) return false;

        ref var shield = ref target.Get<EnergyShieldComponent>();
        ResolveHit(ref shield, ref input, hitPoint, hitNormal, out float absorbed, out fullyAbsorbed, out broke);
        if (absorbed > 0f || broke)
        {
            var ev = new EnergyShieldHitEvent(target, hitPoint, hitNormal, absorbed, shield.CurrentShield, broke);
            EventBus.Send(ref ev);
        }
        return absorbed > 0f;
    }
}
