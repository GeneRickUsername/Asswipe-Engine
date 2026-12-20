using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Physical strikes: a bare-handed blow is two bodies meeting. The striking side's <b>effective mass</b> is the share of
/// its limb's ragdoll bodies the tip carries (a fist about half the arm, an elbow or a knee more of it) plus the share of
/// the whole body the move puts behind it (<see cref="AttackDefinition.BodyShare"/>), stiffened by strength and the
/// limb's condition; the struck side's is the struck body plus the part of the body it is braced by. The contact impulse
/// is the one of a partly elastic collision between the two at the closing speed the limb really has
/// (J = (1 + e) · m₁m₂/(m₁ + m₂) · v), and it is what the hit reaction, the balance and the damage model receive.
/// Tuned by the striker's <see cref="StrikeImpactConfigComponent"/>.
/// </summary>
public sealed class StrikeImpactSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;

    /// <summary>Last contact (tests, debug): the striking and struck effective masses (kg) and the impulse (N·s).</summary>
    public (float Striker, float Struck, float Impulse) LastContact { get; private set; }

    public static StrikeImpactConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<StrikeImpactConfigComponent>() ? e.Get<StrikeImpactConfigComponent>() : new StrikeImpactConfigComponent();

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
    private static (float Chain, float Body) Shares(in StrikeImpactConfigComponent c, AttackLimb limb) => limb switch
    {
        AttackLimb.FootL or AttackLimb.FootR => (c.FootChainShare, c.FootBodyShare),
        AttackLimb.KneeL or AttackLimb.KneeR => (c.KneeChainShare, c.KneeBodyShare),
        AttackLimb.ElbowL or AttackLimb.ElbowR => (c.ElbowChainShare, c.ElbowBodyShare),
        _ => (c.HandChainShare, c.HandBodyShare),
    };

    /// <summary>
    /// Effective mass (kg) of a move's striking point: the share of its limb the tip carries plus the share of the body
    /// behind it, times the stiffness strength and the limb's condition give it. <paramref name="reference"/>: the same for
    /// a whole, baseline limb with the default body share (what the weapon's damage is tuned for).
    /// </summary>
    public float StrikeMass(Entity e, AttackDefinition atk, out float reference)
    {
        var cfg = Config(e);
        var profile = Profile(e);
        float total = profile?.TotalMass ?? cfg.DefaultBodyMassKg;
        bool leg = CombatActionSystem.LegLimb(atk.Limb), left = CombatActionSystem.LeftLimb(atk.Limb);
        var chain = leg ? (left ? cfg.LegChainL : cfg.LegChainR) : (left ? cfg.ArmChainL : cfg.ArmChainR);
        float chainMass = ChainMass(profile, chain);
        if (chainMass <= 0f) chainMass = leg ? total * cfg.LegFallbackShare : total * cfg.ArmFallbackShare;
        var (chainShare, bodyShare) = Shares(cfg, atk.Limb);
        reference = chainShare * chainMass + bodyShare * total;
        float body = atk.BodyShare >= 0f ? atk.BodyShare : bodyShare;
        float limb = LimbConditionComponent.StrengthOf(e, CombatActionSystem.LimbOf(atk.Limb));
        float stiff = MathF.Sqrt(AttributesComponent.StrengthOf(e)) * (cfg.StiffnessBase + cfg.StiffnessCondition * limb);
        return (chainShare * chainMass + body * total) * stiff;
    }

    /// <summary>Effective mass (kg) of the struck body: the body hit plus the part of the body it is braced against.</summary>
    public float StruckMass(Entity target, string bone, HitZone zone)
    {
        var cfg = Config(target);
        var profile = Profile(target);
        float total = profile?.TotalMass ?? cfg.DefaultBodyMassKg;
        float own = BodyMass(profile, bone);
        if (own <= 0f) own = total * cfg.StruckFallbackShare;
        float braced = zone switch
        {
            HitZone.Head => cfg.BracedHead,
            HitZone.Neck => cfg.BracedNeck,
            HitZone.Chest or HitZone.Abdomen or HitZone.Pelvis => cfg.BracedTorso,
            HitZone.UpperLeg or HitZone.UpperArm => cfg.BracedUpperLimb,
            _ => cfg.BracedOther,
        };
        return own + braced * total;
    }

    /// <summary>
    /// Closing speed (m/s) of the attacker's striking limb on <paramref name="hit"/>: its own velocity minus the struck
    /// collider's, along the blow (a glancing brush counts for little; colliders are rough shapes, so keep part of the full speed).
    /// </summary>
    public float ClosingSpeed(in CharacterRayHit hit, Vector3 fist, Vector3 facing, float glanceShare)
    {
        Vector3 rel = fist - _damage.BoneVelocity(hit.Target, hit.Bone);
        Vector3 into = hit.Normal.LengthSquared() > 1e-6f ? -Vector3.Normalize(hit.Normal) : facing;
        float along = Vector3.Dot(rel, into);
        return MathF.Max(along, rel.Length() * glanceShare);
    }

    /// <summary>
    /// Bare-handed blows hit by closing speed: damage goes with the square of the closing speed against the attack's
    /// nominal speed, between the configured limits, and the impulse comes from the limb's real effective mass.
    /// </summary>
    public (float Closing, float Nominal, float Scale) ApplyUnarmedImpact(Entity e, AttackDefinition atk, in CharacterRayHit hit,
        ref DamageInput input, CombatWeaponPrototype w, Vector3 facing, Vector3 tipVelocity, bool haveTipVelocity, MeleeSweepConfigComponent cfg)
    {
        float nominal = MathF.Max(cfg.MinNominalSpeed, w.SwingSpeed * atk.SpeedScale);
        float closing = ClosingSpeed(hit, haveTipVelocity ? tipVelocity : facing * nominal, facing, cfg.GlanceNormalShare);
        float ratio = closing / nominal;
        float scale = Math.Clamp(ratio * ratio, cfg.UnarmedMinDamageScale, cfg.UnarmedMaxDamageScale);
        input.BaseDamage *= scale;
        input.VelocityMps = MathF.Max(cfg.MinNominalSpeed, closing);
        ApplyContactImpulse(e, atk, hit, ref input, w);
        return (closing, nominal, scale);
    }

    /// <summary>Sets the blow's mass so its momentum is the contact impulse, and scales its damage by the effective mass.</summary>
    public void ApplyContactImpulse(Entity e, AttackDefinition atk, in CharacterRayHit hit, ref DamageInput input, CombatWeaponPrototype w)
    {
        var cfg = Config(e);
        if (!cfg.PhysicalStrikes) return;
        float m1 = StrikeMass(e, atk, out float reference) * MathF.Max(0f, w.StrikeMassScale);
        float m2 = StruckMass(hit.Target, hit.Bone, hit.Collider.Zone);
        float reduced = m1 * m2 / MathF.Max(cfg.MinMassKg, m1 + m2);
        float v = MathF.Max(cfg.MinSpeed, input.VelocityMps);
        float impulse = (1f + Math.Clamp(cfg.Restitution, 0f, 1f)) * reduced * v * MathF.Max(0f, cfg.ImpulseScale);
        input.MassKg = impulse / v;
        input.BaseDamage *= Math.Clamp(MathF.Sqrt(m1 / MathF.Max(cfg.MinMassKg, reference)), cfg.MinDamageScale, cfg.MaxDamageScale);
        LastContact = (m1, m2, impulse);
    }
}
