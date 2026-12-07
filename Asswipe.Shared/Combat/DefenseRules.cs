using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Combat;

/// <summary>The defender's side of a hit.</summary>
public struct DefenderState
{
    public bool Evading;
    public bool Ducking;
    public bool Blocking;
    /// <summary>Seconds the guard has been up.</summary>
    public float BlockTime;
    /// <summary>Unit facing on the ground plane.</summary>
    public Vector3 Facing;
    /// <summary>Guard: the shield in the offhand, else the weapon in hand (fists guard too, badly).</summary>
    public CombatWeaponPrototype? Guard;

    /// <summary>Where the hit lands on the body (world), when known: block zones and rails need it.</summary>
    public bool HasHitPoint;
    public Vector3 HitPoint;
    /// <summary>The defender's rig frame (block zones are authored in it).</summary>
    public Vector3 RigOrigin;
    public Quaternion RigRotation;
    /// <summary>The zone the guard covers this frame (null = none, or a character without zones).</summary>
    public Asswipe.Shared.Components.Combat.BlockZone? ActiveZone;
    /// <summary>Block rails of the guarding weapons, in world space this frame.</summary>
    public List<BlockRailWorld>? Rails;
}

/// <summary>A weapon's block rail placed in the world.</summary>
public struct BlockRailWorld
{
    public string Name;
    public Vector3 A, B;
    public float Radius;
    public float Absorb;
    public bool CanParry;
}

/// <summary>What stopped a defended hit: a rail (by name), the active zone, or the old guard arc.</summary>
public struct DefenseDetail
{
    public string? Rail;
    public float RailAbsorb;
    public bool InZone;
}

/// <summary>
/// Pure defense rules shared by players and enemies. Order: evasion frames, ducking under high attacks, then the guard
/// (parry window, guard break, block). Bullets are only stopped by a shield; melee and thrown weapons by any guard in
/// its arc. What a block lets through is resolved by DamageSystem through the shield's layers and the armor.
/// </summary>
public static class DefenseRules
{
    /// <summary>How far back along its path a hit is traced for rail contact (m), and the attacking edge's thickness.</summary>
    public const float RailTraceLength = 0.7f;
    public const float AttackRadius = 0.05f;
    /// <summary>Slack around the active block zone's box (m).</summary>
    public const float ZoneMargin = 0.08f;

    public static DefenseOutcome Resolve(in DefenderState defender, in DamageInput input, HitZone zone) =>
        Resolve(defender, input, zone, out _);

    /// <summary>
    /// With block zones or rails, the guard is physical: a hit is stopped only if its path (traced back
    /// <see cref="RailTraceLength"/> from where it lands) crosses one of the guarding weapon's rails, or it lands inside the
    /// active zone. Only rail contact can parry. Without either, the old frontal guard arc applies.
    /// </summary>
    public static DefenseOutcome Resolve(in DefenderState defender, in DamageInput input, HitZone zone, out DefenseDetail detail)
    {
        detail = default;
        bool bullet = input.Type == DamageType.Ballistic;

        if (defender.Evading && !bullet) return DefenseOutcome.Evaded;

        if (defender.Ducking && (input.Height == AttackHeight.High || (!input.IsMelee && zone is HitZone.Head or HitZone.Neck)))
            return DefenseOutcome.Ducked;

        var guard = defender.Guard;
        if (!defender.Blocking || guard == null) return DefenseOutcome.None;
        bool parryable = false;

        bool shield = guard.Kind == WeaponKind.Shield || guard.ShieldLayers.Count > 0;
        if (!input.IsMelee && !shield && input.Type != DamageType.Throwable) return DefenseOutcome.None; // can't sword-block a bullet or arrow

        bool physical = defender.HasHitPoint && (defender.ActiveZone != null || defender.Rails is { Count: > 0 });
        if (physical)
        {
            Vector3 dir = input.Direction.LengthSquared() > 1e-8f ? Vector3.Normalize(input.Direction) : Vector3.UnitZ;
            Vector3 end = defender.HitPoint, start = end - dir * RailTraceLength;
            float best = float.MaxValue;
            if (defender.Rails != null)
                foreach (var rail in defender.Rails)
                {
                    float gap = SegmentDistance(start, end, rail.A, rail.B) - rail.Radius - AttackRadius;
                    if (gap <= 0f && gap < best) { best = gap; detail.Rail = rail.Name; detail.RailAbsorb = rail.Absorb; parryable = rail.CanParry; }
                }
            if (defender.ActiveZone != null)
            {
                Vector3 local = Vector3.Transform(defender.HitPoint - defender.RigOrigin, Quaternion.Inverse(defender.RigRotation));
                detail.InZone = defender.ActiveZone.Contains(local, ZoneMargin);
            }
            if (detail.Rail == null && !detail.InZone) return DefenseOutcome.None; // through the opening

            if (detail.Rail != null && parryable && defender.BlockTime <= guard.ParryWindow && !bullet) return DefenseOutcome.Parried;
            if (input.Momentum > guard.GuardStrength) return DefenseOutcome.GuardBroken;
            return DefenseOutcome.Blocked;
        }

        // In the guard arc: the attack comes from in front.
        Vector3 from = -input.Direction;
        from.Y = 0f;
        Vector3 facing = defender.Facing;
        facing.Y = 0f;
        if (from.LengthSquared() > 1e-6f && facing.LengthSquared() > 1e-6f)
        {
            float cos = Vector3.Dot(Vector3.Normalize(from), Vector3.Normalize(facing));
            if (cos < MathF.Cos(guard.GuardArcDegrees * 0.5f * MathF.PI / 180f)) return DefenseOutcome.None;
        }

        if (defender.BlockTime <= guard.ParryWindow && !bullet) return DefenseOutcome.Parried;
        if (input.Momentum > guard.GuardStrength) return DefenseOutcome.GuardBroken;
        return DefenseOutcome.Blocked;
    }

    /// <summary>Closest distance between segments p0-p1 and q0-q1.</summary>
    public static float SegmentDistance(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1)
    {
        Vector3 d1 = p1 - p0, d2 = q1 - q0, r = p0 - q0;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float sP, tQ;
        if (a <= 1e-9f && e <= 1e-9f) return Vector3.Distance(p0, q0);
        if (a <= 1e-9f) { sP = 0f; tQ = Math.Clamp(f / e, 0f, 1f); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= 1e-9f) { tQ = 0f; sP = Math.Clamp(-c / a, 0f, 1f); }
            else
            {
                float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                sP = denom > 1e-9f ? Math.Clamp((b * f - c * e) / denom, 0f, 1f) : 0f;
                tQ = (b * sP + f) / e;
                if (tQ < 0f) { tQ = 0f; sP = Math.Clamp(-c / a, 0f, 1f); }
                else if (tQ > 1f) { tQ = 1f; sP = Math.Clamp((b - c) / a, 0f, 1f); }
            }
        }
        return Vector3.Distance(p0 + d1 * sP, q0 + d2 * tQ);
    }
}
