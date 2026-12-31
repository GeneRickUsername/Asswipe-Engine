using System.Numerics;
using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.Movement;

/// <summary>Result severity class of an oblique parkour or fall impact.</summary>
public enum ImpactOutcome : byte
{
    None = 0,
    /// <summary>Shallow grazing angle (&lt;25°) and low normal speed: deflect cleanly along wall/surface without ragdolling.</summary>
    GlancingDeflect = 1,
    /// <summary>Moderate bad-angle hit while upright: stagger/bounce back + light bruise, no ragdoll.</summary>
    StaggerBounce = 2,
    /// <summary>Prepared high landing (e.g. 6.5-8.8 m/s unrolled): heavy landing compression + mild lower-limb stress.</summary>
    HardLanding = 3,
    /// <summary>Botched vault / shin clip: sharp forward trip angular impulse into ragdoll!</summary>
    TripRagdoll = 4,
    /// <summary>High-speed wall slam, head-first blow, FOOSH arm collapse, or catastrophic drop: real trauma + immediate ragdoll!</summary>
    TraumaRagdoll = 5,
}

/// <summary>Inputs describing a surface collision during parkour, vaulting, wall-running, or falling.</summary>
public struct ObliqueImpactInput
{
    /// <summary>Relative velocity of character against the struck surface (m/s).</summary>
    public Vector3 RelativeVelocity;
    /// <summary>Unit outward surface normal pointing away from the obstacle/ground.</summary>
    public Vector3 SurfaceNormal;
    /// <summary>Character local up vector.</summary>
    public Vector3 Up;
    /// <summary>True if actively executing a diagonal Parkour Roll (Puddle &amp; Maulder 2013: ~35% GRF reduction!).</summary>
    public bool ActiveParkourRoll;
    /// <summary>True if landing upright feet-first with intact legs.</summary>
    public bool FeetFirstPrepared;
    /// <summary>True if hitting head-first / diving / mid-flip without shoulder tuck.</summary>
    public bool HeadFirstExposed;
    /// <summary>True if catching impact on outstretched hands (FOOSH) without rolling.</summary>
    public bool HandFirstOutstretched;
    /// <summary>True if shins/knees clipped an obstacle lip during a botched vault or jump.</summary>
    public bool ShinClipObstacle;
    /// <summary>Surface stiffness/hardness (1.0 = concrete/steel, 0.5 = dirt/wood, 0.25 = padded/snow).</summary>
    public float SurfaceHardness;
}

/// <summary>Biomechanical oblique-impact trauma &amp; ragdoll decision.</summary>
public struct ObliqueImpactResult
{
    public ImpactOutcome Outcome;
    /// <summary>Normal impact speed component v_n = max(0, -v · n) (m/s).</summary>
    public float NormalSpeed;
    /// <summary>Tangential sliding speed component v_t (m/s).</summary>
    public float TangentialSpeed;
    /// <summary>Incidence angle alpha = atan2(v_n, v_t) in degrees (0° = pure graze, 90° = dead-stop perpendicular slam).</summary>
    public float IncidenceAngleDeg;
    /// <summary>Effective trauma-scaled normal speed after roll / surface compliance mitigation (m/s).</summary>
    public float EffectiveNormalSpeed;
    /// <summary>Primary anatomical limb taking blunt trauma.</summary>
    public Limb PrimaryLimb;
    /// <summary>Exact anatomical bone struck (e.g. "head", "chest", "forearm.R", "shin.L") passed to <see cref="Asswipe.Shared.Systems.Body.WoundWork.Hurt"/>.</summary>
    public string? TargetBone;
    /// <summary>Secondary limb (e.g. both legs on catastrophic drop landing, or None).</summary>
    public bool BothLegs;
    /// <summary>Blunt damage to feed into <see cref="Asswipe.Shared.Systems.Body.WoundWork.Hurt"/>.</summary>
    public float WoundDamage;
    /// <summary>True when impact triggers immediate active ragdoll (<c>FallSystem.StartFlail</c>).</summary>
    public bool TriggersRagdoll;
    /// <summary>Rebound + tangential slide velocity for seamless ragdoll or stagger handoff.</summary>
    public Vector3 PostImpactVelocity;
    /// <summary>Induced angular spin (rad/s) for forward shin-clip trips or oblique wall-slam tumble!</summary>
    public Vector3 AngularSpinRadPerSec;
}

/// <summary>
/// Stage 5D Oblique Impact Trauma &amp; Ragdoll Gate grounded in:
/// <list type="bullet">
/// <item>Puddle &amp; Maulder (2013, JSSM) &amp; Hukin et al. (2020): Parkour rolls attenuate peak GRF by ~30-35% via extended deceleration time.</item>
/// <item>AIS / HIC / Stapp Car Crash / IRCOBI fracture thresholds: Skull (~3.5-4.5 m/s, HIC 700-1000), Distal Radius FOOSH (~3.0-4.2 m/s),
/// Thoracic wall slam (~5.2 m/s), Tibia/Femur axial drop (~8.8 m/s unrolled, ~11.2 m/s rolled).</item>
/// </list>
/// </summary>
public static class ParkourImpactTrauma
{
    public static ObliqueImpactResult Evaluate(in ObliqueImpactInput input)
    {
        Vector3 n = input.SurfaceNormal.LengthSquared() > 1e-6f ? Vector3.Normalize(input.SurfaceNormal) : Vector3.UnitY;
        Vector3 up = input.Up.LengthSquared() > 1e-6f ? Vector3.Normalize(input.Up) : Vector3.UnitY;
        Vector3 v = input.RelativeVelocity;

        float vn = MathF.Max(0f, -Vector3.Dot(v, n));
        Vector3 vTan = v + n * vn;
        float vt = vTan.Length();
        float angleDeg = (vn + vt) > 1e-4f ? MathF.Atan2(vn, vt) * (180f / MathF.PI) : 0f;
        float hardness = Math.Clamp(input.SurfaceHardness > 0.05f ? input.SurfaceHardness : 1.0f, 0.25f, 1.35f);

        // Parkour roll extends impact duration -> ~42% attenuation of peak normal impulse!
        float rollMit = input.ActiveParkourRoll ? 0.58f : 1.0f;
        float effVn = vn * rollMit * MathF.Sqrt(hardness);

        // Base rebound velocity preserving tangential glide
        Vector3 rebound = vTan * 0.65f + n * (vn * 0.28f);
        // Oblique tumble spin axis = n x vTan
        Vector3 tumbleAxis = Vector3.Cross(n, vTan);
        Vector3 obliqueSpin = tumbleAxis.LengthSquared() > 1e-4f
            ? Vector3.Normalize(tumbleAxis) * Math.Clamp(vt * 1.15f, 0f, 12f)
            : Vector3.Zero;

        // 1. Botched Vault / Shin Clip: feet snag lip while torso carries forward momentum -> violent forward pitch trip ragdoll!
        if (input.ShinClipObstacle && vt + vn > 3.4f)
        {
            Vector3 fwd = v.LengthSquared() > 1e-4f ? Vector3.Normalize(v) : Vector3.UnitZ;
            Vector3 pitchAxis = Vector3.Cross(up, fwd);
            if (pitchAxis.LengthSquared() > 1e-5f) pitchAxis = Vector3.Normalize(pitchAxis);
            return new ObliqueImpactResult
            {
                Outcome = ImpactOutcome.TripRagdoll,
                NormalSpeed = vn,
                TangentialSpeed = vt,
                IncidenceAngleDeg = angleDeg,
                EffectiveNormalSpeed = effVn,
                PrimaryLimb = Limb.LegL,
                BothLegs = true,
                WoundDamage = Math.Clamp((vt + vn - 3.0f) * 3.5f * hardness, 3f, 22f),
                TriggersRagdoll = true,
                PostImpactVelocity = fwd * (vt * 0.72f) + up * 1.1f,
                AngularSpinRadPerSec = pitchAxis * Math.Clamp((vt + vn) * 1.65f, 4.5f, 14f),
            };
        }

        // 2. Head-First / Mid-Flip Exposed Impact (Skull/HIC threshold ~3.5-4.2 m/s onto rigid surface!)
        if (input.HeadFirstExposed && effVn >= 3.4f)
        {
            float dmg = Math.Clamp((effVn - 2.8f) * (effVn - 2.8f) * 4.2f, 8f, 85f);
            return new ObliqueImpactResult
            {
                Outcome = ImpactOutcome.TraumaRagdoll,
                NormalSpeed = vn,
                TangentialSpeed = vt,
                IncidenceAngleDeg = angleDeg,
                EffectiveNormalSpeed = effVn,
                PrimaryLimb = Limb.ArmL,
                TargetBone = "head",
                WoundDamage = dmg,
                TriggersRagdoll = true,
                PostImpactVelocity = rebound,
                AngularSpinRadPerSec = obliqueSpin * 1.35f,
            };
        }

        // 3. FOOSH (Fall On Outstretched Hand without rolling: distal radius fails ~3.8-4.5 m/s)
        if (input.HandFirstOutstretched && !input.ActiveParkourRoll && effVn >= 4.0f)
        {
            float dmg = Math.Clamp((effVn - 3.4f) * (effVn - 3.4f) * 3.2f, 6f, 52f);
            return new ObliqueImpactResult
            {
                Outcome = ImpactOutcome.TraumaRagdoll,
                NormalSpeed = vn,
                TangentialSpeed = vt,
                IncidenceAngleDeg = angleDeg,
                EffectiveNormalSpeed = effVn,
                PrimaryLimb = Limb.ArmR,
                TargetBone = "forearm.R",
                WoundDamage = dmg,
                TriggersRagdoll = true,
                PostImpactVelocity = rebound,
                AngularSpinRadPerSec = obliqueSpin,
            };
        }

        // 4. Feet-First Ground Landing (Prepared Eccentric Absorption + Auto-Roll Mitigation vs Catastrophic Drop!)
        bool isGround = Vector3.Dot(n, up) > 0.55f;
        if (isGround && input.FeetFirstPrepared)
        {
            // Safe absorption envelope: <= 7.8 m/s unrolled (~3.1m drop), <= 13.4 m/s rolled (~9.1m drop)!
            if (effVn < 7.8f)
            {
                return new ObliqueImpactResult
                {
                    Outcome = ImpactOutcome.None,
                    NormalSpeed = vn,
                    TangentialSpeed = vt,
                    IncidenceAngleDeg = angleDeg,
                    EffectiveNormalSpeed = effVn,
                    PrimaryLimb = Limb.LegL,
                    PostImpactVelocity = vTan,
                };
            }
            // Hard landing (7.8..11.2 m/s effective): mild ankle/shin stress, stays on feet / rolls out!
            if (effVn < 11.2f)
            {
                return new ObliqueImpactResult
                {
                    Outcome = ImpactOutcome.HardLanding,
                    NormalSpeed = vn,
                    TangentialSpeed = vt,
                    IncidenceAngleDeg = angleDeg,
                    EffectiveNormalSpeed = effVn,
                    PrimaryLimb = Limb.LegL,
                    BothLegs = true,
                    WoundDamage = Math.Clamp((effVn - 7.6f) * 3.8f, 1.5f, 16f),
                    TriggersRagdoll = false,
                    PostImpactVelocity = vTan * 0.78f,
                };
            }
            // Catastrophic drop (>= 11.2 m/s effective -> >6.4m unrolled or >19m rolled!): leg buckle + fracture risk + ragdoll!
            float legDmg = Math.Clamp((effVn - 9.8f) * (effVn - 9.8f) * 3.4f, 14f, 80f);
            return new ObliqueImpactResult
            {
                Outcome = ImpactOutcome.TraumaRagdoll,
                NormalSpeed = vn,
                TangentialSpeed = vt,
                IncidenceAngleDeg = angleDeg,
                EffectiveNormalSpeed = effVn,
                PrimaryLimb = Limb.LegL,
                BothLegs = true,
                WoundDamage = legDmg,
                TriggersRagdoll = true,
                PostImpactVelocity = vTan * 0.55f + n * 0.6f,
                AngularSpinRadPerSec = obliqueSpin,
            };
        }

        // 5. Wall / Obstacle Surface Collision (Glancing Deflect vs Bad-Angle Stagger vs High-Speed Thoracic Slam!)
        if (angleDeg < 25f && effVn < 3.2f)
        {
            return new ObliqueImpactResult
            {
                Outcome = vn > 0.6f ? ImpactOutcome.GlancingDeflect : ImpactOutcome.None,
                NormalSpeed = vn,
                TangentialSpeed = vt,
                IncidenceAngleDeg = angleDeg,
                EffectiveNormalSpeed = effVn,
                PrimaryLimb = Limb.ArmR,
                PostImpactVelocity = vTan * 0.88f + n * 0.25f,
            };
        }

        if (effVn < 5.2f)
        {
            return new ObliqueImpactResult
            {
                Outcome = effVn >= 3.2f ? ImpactOutcome.StaggerBounce : ImpactOutcome.GlancingDeflect,
                NormalSpeed = vn,
                TangentialSpeed = vt,
                IncidenceAngleDeg = angleDeg,
                EffectiveNormalSpeed = effVn,
                PrimaryLimb = Limb.ArmR,
                TargetBone = "chest",
                WoundDamage = effVn >= 3.4f ? Math.Clamp((effVn - 3.2f) * 3.2f, 1f, 8f) : 0f,
                TriggersRagdoll = false,
                PostImpactVelocity = rebound,
            };
        }

        // High-speed steep wall slam (effVn >= 5.2 m/s): thoracic blunt trauma + active ragdoll!
        float torsoDmg = Math.Clamp((effVn - 4.4f) * (effVn - 4.4f) * 3.4f, 10f, 75f);
        return new ObliqueImpactResult
        {
            Outcome = ImpactOutcome.TraumaRagdoll,
            NormalSpeed = vn,
            TangentialSpeed = vt,
            IncidenceAngleDeg = angleDeg,
            EffectiveNormalSpeed = effVn,
            PrimaryLimb = Limb.ArmR,
            TargetBone = "chest",
            WoundDamage = torsoDmg,
            TriggersRagdoll = true,
            PostImpactVelocity = rebound,
            AngularSpinRadPerSec = obliqueSpin,
        };
    }
}
