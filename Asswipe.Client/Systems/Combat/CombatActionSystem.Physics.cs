using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Physical strikes: a bare-handed blow is two bodies meeting. The striking side's <b>effective mass</b> is the share of
/// its limb's ragdoll bodies the tip carries (a fist about half the arm, an elbow or a knee more of it) plus the share of
/// the whole body the move puts behind it (<see cref="AttackDefinition.BodyShare"/>), stiffened by strength and the
/// limb's condition; the struck side's is the struck body plus the part of the body it is braced by. The contact impulse
/// is the one of a partly elastic collision between the two at the closing speed the limb really has
/// (J = (1 + e) · m₁m₂/(m₁ + m₂) · v), and it is what the hit reaction, the balance and the damage model receive.
/// <para>Blocked blows: the limb that bounces off a guard is knocked back by the guard (its chain goes into the partial
/// ragdoll for a moment, the muscles taking it back), the guarding arm is driven back by the blow, and both bodies'
/// balance takes the rest.</para>
/// </summary>
public sealed partial class CombatActionSystem
{
    [Dependency] private BalanceSystem _balance = default!;

    /// <summary>Contact impulses from the limbs' and bodies' masses (off: the weapon's fixed fist mass).</summary>
    public bool PhysicalStrikes = true;
    /// <summary>Restitution of a blow (flesh on flesh: most of the energy goes into the bodies).</summary>
    public float StrikeRestitution = 0.2f;
    /// <summary>Overall scale of the contact impulse (tuning).</summary>
    public float StrikeImpulseScale = 0.8f;
    /// <summary>Share of a bounced blow's impulse that throws the striking limb back.</summary>
    public float DeflectShare = 0.55f;
    /// <summary>Share of a blocked blow's impulse that drives the guarding arm back.</summary>
    public float GuardPushShare = 0.35f;

    /// <summary>Last contact (tests, debug): the striking and struck effective masses (kg) and the impulse (N·s).</summary>
    public (float Striker, float Struck, float Impulse) LastContact { get; private set; }
    /// <summary>Last deflection of a striking limb (tests): the attacker, the bone and the impulse.</summary>
    public (Entity Attacker, string Bone, float Impulse) LastDeflect { get; private set; }

    private static readonly string[] ArmChainL = { "upper_arm.L", "forearm.L", "hand.L" };
    private static readonly string[] ArmChainR = { "upper_arm.R", "forearm.R", "hand.R" };
    private static readonly string[] LegChainL = { "thigh.L", "shin.L", "foot.L" };
    private static readonly string[] LegChainR = { "thigh.R", "shin.R", "foot.R" };

    private static bool LeftLimb(AttackLimb l) => l is AttackLimb.HandL or AttackLimb.FootL or AttackLimb.KneeL or AttackLimb.ElbowL;
    private static bool LegLimb(AttackLimb l) => l is AttackLimb.FootL or AttackLimb.FootR or AttackLimb.KneeL or AttackLimb.KneeR;

    /// <summary>The limb of the body a move strikes with.</summary>
    public static Limb LimbOf(AttackLimb l) => LegLimb(l) ? (LeftLimb(l) ? Limb.LegL : Limb.LegR) : (LeftLimb(l) ? Limb.ArmL : Limb.ArmR);

    private RagdollProfilePrototype? Profile(Entity rig)
    {
        if (!rig.IsAlive() || !rig.Has<RagdollComponent>()) return null;
        var id = rig.Get<RagdollComponent>().Profile;
        return id.IsValid ? Proto.TryIndex<RagdollProfilePrototype>(id.Id!) : null;
    }

    private static float BodyMass(RagdollProfilePrototype? profile, string bone)
    {
        if (profile == null) return 0f;
        float sum = 0f;
        foreach (var b in profile.Bodies) sum += MathF.Max(0f, b.MassFraction);
        foreach (var b in profile.Bodies)
            if (b.Bone == bone) return profile.TotalMass * MathF.Max(0f, b.MassFraction) / MathF.Max(1e-4f, sum);
        return 0f;
    }

    private static float ChainMass(RagdollProfilePrototype? profile, string[] chain)
    {
        float m = 0f;
        foreach (var b in chain) m += BodyMass(profile, b);
        return m;
    }

    /// <summary>Share of the limb's chain mass the striking point carries, and the move's default share of the body.</summary>
    private static (float Chain, float Body) Shares(AttackLimb limb) => limb switch
    {
        AttackLimb.FootL or AttackLimb.FootR => (0.4f, 0.03f),
        AttackLimb.KneeL or AttackLimb.KneeR => (0.6f, 0.06f),
        AttackLimb.ElbowL or AttackLimb.ElbowR => (0.7f, 0.05f),
        _ => (0.55f, 0.04f),
    };

    /// <summary>
    /// Effective mass (kg) of a move's striking point: the share of its limb the tip carries plus the share of the body
    /// behind it, times the stiffness strength and the limb's condition give it. <paramref name="reference"/>: the same for
    /// a whole, baseline limb with the default body share (what the weapon's damage is tuned for).
    /// </summary>
    public float StrikeMass(Entity e, AttackDefinition atk, out float reference)
    {
        var profile = Profile(e);
        float total = profile?.TotalMass ?? 75f;
        var chain = LegLimb(atk.Limb) ? (LeftLimb(atk.Limb) ? LegChainL : LegChainR) : (LeftLimb(atk.Limb) ? ArmChainL : ArmChainR);
        float chainMass = ChainMass(profile, chain);
        if (chainMass <= 0f) chainMass = LegLimb(atk.Limb) ? total * 0.16f : total * 0.05f;
        var (chainShare, bodyShare) = Shares(atk.Limb);
        reference = chainShare * chainMass + bodyShare * total;
        float body = atk.BodyShare >= 0f ? atk.BodyShare : bodyShare;
        float limb = LimbConditionComponent.StrengthOf(e, LimbOf(atk.Limb));
        float stiff = MathF.Sqrt(AttributesComponent.StrengthOf(e)) * (0.45f + 0.55f * limb);
        return (chainShare * chainMass + body * total) * stiff;
    }

    /// <summary>Effective mass (kg) of the struck body: the body hit plus the part of the body it is braced against.</summary>
    public float StruckMass(Entity target, string bone, HitZone zone)
    {
        var profile = Profile(target);
        float total = profile?.TotalMass ?? 75f;
        float own = BodyMass(profile, bone);
        if (own <= 0f) own = total * 0.05f;
        float braced = zone switch
        {
            HitZone.Head => 0.03f,
            HitZone.Neck => 0.05f,
            HitZone.Chest or HitZone.Abdomen or HitZone.Pelvis => 0.12f,
            HitZone.UpperLeg or HitZone.UpperArm => 0.04f,
            _ => 0.015f,
        };
        return own + braced * total;
    }

    /// <summary>Sets the blow's mass so its momentum is the contact impulse, and scales its damage by the effective mass.</summary>
    private void ApplyContactImpulse(Entity e, AttackDefinition atk, in CharacterRayHit hit, ref DamageInput input, CombatWeaponPrototype w)
    {
        float m1 = StrikeMass(e, atk, out float reference) * MathF.Max(0f, w.StrikeMassScale);
        float m2 = StruckMass(hit.Target, hit.Bone, hit.Collider.Zone);
        float reduced = m1 * m2 / MathF.Max(0.1f, m1 + m2);
        float v = MathF.Max(0.5f, input.VelocityMps);
        float impulse = (1f + Math.Clamp(StrikeRestitution, 0f, 1f)) * reduced * v * MathF.Max(0f, StrikeImpulseScale);
        input.MassKg = impulse / v;
        input.BaseDamage *= Math.Clamp(MathF.Sqrt(m1 / MathF.Max(0.1f, reference)), 0.55f, 1.5f);
        LastContact = (m1, m2, impulse);
    }

    /// <summary>The blow bounced off a guard: the striking limb is thrown back by it and the defender's balance takes some.</summary>
    private void DeflectStrike(Entity e, AttackDefinition atk, Vector3 dir, float impulse, Vector3D<double> at)
    {
        string bone = Asswipe.Client.Systems.Animation.AttackAnimationSystem.EffectorBone(atk.Limb);
        float j = impulse * DeflectShare;
        if (j <= 0f) return;
        // Partial physics on the striking chain (strong muscles take it back), the blow's direction reversed.
        _reactions.React(new CharacterHitEvent(e, bone, at, -dir, j, 0f, HitFlags.Blocked));
        _balance.Push(e, -dir * (j * 0.35f / MathF.Max(20f, MassOf(e))));
        LastDeflect = (e, bone, j);
    }

    /// <summary>A guard took a blow: the guarding arm is driven back and the defender's centre of mass pushed.</summary>
    private void PushGuard(Entity target, string armBone, Vector3 dir, float impulse, Vector3D<double> at)
    {
        if (impulse <= 0f) return;
        if (!string.IsNullOrEmpty(armBone))
            _reactions.React(new CharacterHitEvent(target, armBone, at, dir, impulse * GuardPushShare, 0f, HitFlags.Blocked));
        _balance.Push(target, dir * (impulse * 0.5f / MathF.Max(20f, MassOf(target))));
    }

    private static float MassOf(Entity e) =>
        e.IsAlive() && e.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>() ? e.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>().Mass : 75f;
}
