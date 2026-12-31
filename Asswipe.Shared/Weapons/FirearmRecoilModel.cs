using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// Mass- and grip-aware firearm recoil and handling physics:
/// <list type="bullet">
/// <item><b>Upward-dominant kick</b>: because firearms are held in front of the body with the bore above the grip/wrist
/// pivot, shot impulse drives the muzzle noticeably more <em>upward</em> (muzzle flip + vertical hop) than straight back.</item>
/// <item><b>Severe one-handed penalty</b>: firing without a live support hand greatly amplifies muzzle climb, yaw/roll whip,
/// and wobble, especially on heavier long guns.</item>
/// <item><b>Weight trade-off</b>: heavier firearms swing, follow, and raise to sights more slowly, while their higher mass
/// and rotational inertia absorb more recoil impulse per shot.</item>
/// </list>
/// </summary>
public static class FirearmRecoilModel
{
    /// <summary>Reference carbine/handgun baseline mass (kg) and pitch inertia (kg·m²).</summary>
    public const float ReferenceMassKg = 2.5f;
    public const float ReferenceInertia = 0.045f;
    public const float DefaultPistolMassKg = 1.2f;
    public const float DefaultRifleMassKg = 3.5f;

    public readonly record struct WeaponMassInfo(float MassKg, float Inertia, float BoreHeight);

    public readonly record struct HandlingProfile(
        float FollowFrequency,
        float FollowDamping,
        float FollowResponse,
        float TurnSpeed,
        float AdsSpeed,
        float AdsFollowBlend,
        float PosStiffness,
        float PosDamping,
        float RotStiffness,
        float RotDamping);

    public readonly record struct ShotImpulse(
        Vector3 LinearVelocity,
        float PitchVelocity,
        float YawVelocity,
        float RollVelocity);

    /// <summary>Resolves mass (kg), rotational inertia (kg·m²), and bore-over-grip lever arm (m) for a firearm.</summary>
    public static WeaponMassInfo ResolveMass(WeaponDefinitionPrototype? def, CombatWeaponPrototype? weapon = null)
    {
        bool twoHandedDesign = weapon?.TwoHanded == true
            || (def?.FindSocket(WeaponSocketKind.SupportHand) is { } sup
                && def.FindSocket(WeaponSocketKind.Grip) is { } grp
                && (sup.Position - grp.Position).Length() > 0.14f);

        float mass = 0f;
        float inertia = 0f;
        if (def?.Mechanism?.Hold is { } hold)
        {
            // WeaponHold defaults to 1.6 kg / 0.012 kg·m²; prefer CombatWeaponPrototype.MassKg when Hold wasn't customized on a pistol.
            mass = hold.Mass;
            inertia = hold.Inertia;
            if (weapon != null && weapon.MassKg > 0.1f && MathF.Abs(hold.Mass - 1.6f) < 1e-3f)
                mass = weapon.MassKg;
        }
        else if (weapon != null && weapon.MassKg > 0.1f)
        {
            mass = weapon.MassKg;
        }

        if (mass <= 0.1f) mass = twoHandedDesign ? DefaultRifleMassKg : DefaultPistolMassKg;
        mass = Math.Clamp(mass, 0.4f, 25f);

        if (inertia <= 1e-4f)
        {
            // Approximate rotational inertia about the grip: long guns have a longer lever arm than handguns.
            float radiusGyration = twoHandedDesign ? 0.14f : 0.085f;
            inertia = mass * radiusGyration * radiusGyration;
        }
        inertia = Math.Clamp(inertia, 0.004f, 1.2f);

        float boreHeight = 0.075f;
        if (def != null)
        {
            var muzzle = def.FindSocket(WeaponSocketKind.Muzzle);
            var grip = def.FindSocket(WeaponSocketKind.Grip);
            if (muzzle != null && grip != null)
                boreHeight = Math.Clamp(muzzle.Position.Y - grip.Position.Y, 0.03f, 0.18f);
        }

        return new WeaponMassInfo(mass, inertia, boreHeight);
    }

    /// <summary>Computes mass-, grip-, and strength-scaled weapon movement, ADS speed, and recoil recovery springs.</summary>
    public static HandlingProfile ComputeHandling(float massKg, float inertia, bool twoHanded, float armStrength = 1f)
    {
        float mass = Math.Clamp(massKg, 0.4f, 25f);
        float inert = Math.Clamp(inertia, 0.004f, 1.2f);
        float str = Math.Clamp(armStrength, 0.35f, 2.0f);
        float sqrtStr = MathF.Sqrt(str);

        // One-handed grips have lower control authority, especially on heavier firearms.
        float heavyOverload = twoHanded ? 1f : 1f / (1f + MathF.Max(0f, mass - 1.4f) * 0.14f);
        float gripFollowScale = (twoHanded ? 1f : 0.72f) * heavyOverload;

        // Heavier weapons follow hand/body motion and swing more slowly (omega ~ 1 / sqrt(mass)).
        float followFreq = Math.Clamp(5.2f * MathF.Sqrt(1.8f / mass) * gripFollowScale * sqrtStr, 1.6f, 7.6f);
        float followDamp = twoHanded ? 0.68f : 0.48f;
        float followResp = twoHanded ? 0.9f : 0.45f;

        // Angular turn tracking speed (rad/s equivalent for exponential slerp): pistols flick fast, heavy MGs drag noticeably.
        float turnSpeed = Math.Clamp(22f * MathF.Sqrt(0.035f / inert) * gripFollowScale * sqrtStr, 4.5f, 34f);

        // ADS raise rate (1 / seconds): 1.2 kg pistol ~0.12 s, 3.6 kg rifle ~0.21 s, 6.0 kg MG ~0.27 s.
        float adsSpeed = ComputeAdsSpeed(mass, twoHanded, str);

        // Even while ADS, heavier weapons retain perceptible inertia instead of snapping 100% weightlessly.
        float heavyFraction = Math.Clamp((mass - 1.0f) / 6.0f, 0f, 1f);
        float adsFollowBlend = Math.Clamp(0.86f - 0.36f * heavyFraction - (twoHanded ? 0f : 0.14f), 0.28f, 0.88f);

        // Recoil recovery spring constants: heavier guns recover with a deeper, slower cadence; one-handed guns wobble much more.
        float posOmega = Math.Clamp(16.5f * MathF.Sqrt(ReferenceMassKg / mass) * (twoHanded ? 1f : 0.66f) * sqrtStr, 7.5f, 24f);
        float posZeta = twoHanded ? 0.74f : 0.44f;
        float posStiff = posOmega * posOmega;
        float posDamp = 2f * posZeta * posOmega;

        float rotOmega = Math.Clamp(14.5f * MathF.Sqrt(ReferenceInertia / inert) * (twoHanded ? 1f : 0.56f) * sqrtStr, 5.5f, 22f);
        float rotZeta = twoHanded ? 0.70f : 0.38f;
        float rotStiff = rotOmega * rotOmega;
        float rotDamp = 2f * rotZeta * rotOmega;

        return new HandlingProfile(
            followFreq,
            followDamp,
            followResp,
            turnSpeed,
            adsSpeed,
            adsFollowBlend,
            posStiff,
            posDamp,
            rotStiff,
            rotDamp);
    }

    /// <summary>ADS zoom/raise rate (progress per second) scaled by weapon mass and grip.</summary>
    public static float ComputeAdsSpeed(float massKg, bool twoHanded, float armStrength = 1f)
    {
        float mass = Math.Clamp(massKg, 0.4f, 25f);
        float str = MathF.Sqrt(Math.Clamp(armStrength, 0.35f, 2.0f));
        float handScale = twoHanded ? 1f : 0.78f;
        return Math.Clamp(7.4f * MathF.Sqrt(1.5f / mass) * handScale * str, 2.2f, 9.5f);
    }

    /// <summary>
    /// Computes the per-shot weapon-space recoil impulse (linear m/s and angular rad/s):
    /// <list type="bullet">
    /// <item>Strictly more <b>upward</b> (+Y hop &amp; upward muzzle flip) than rearward (-Z shove).</item>
    /// <item>Inversely scaled by weapon mass &amp; rotational inertia.</item>
    /// <item>Severely amplified when firing one-handed (especially for heavier/long weapons).</item>
    /// </list>
    /// </summary>
    public static ShotImpulse ComputeShotImpulse(
        Vector3 authoredKick,
        float authoredRise,
        float recoilPitch,
        float recoilYaw,
        in WeaponMassInfo massInfo,
        bool twoHanded,
        float adsScale = 1f,
        float armStrength = 1f,
        float sideRand = 0f,
        float climbRand = 1f,
        float oneHandBaseMultiplier = 2.4f)
    {
        float mass = Math.Clamp(massInfo.MassKg, 0.4f, 25f);
        float inertia = Math.Clamp(massInfo.Inertia, 0.004f, 1.2f);
        float bore = Math.Clamp(massInfo.BoreHeight, 0.03f, 0.18f);
        float strengthDiv = Math.Clamp(MathF.Sqrt(Math.Clamp(armStrength, 0.35f, 2.0f)), 0.6f, 1.4f);

        // Conservation of momentum: heavier mass & inertia resist recoil kick and muzzle flip.
        float linearMassFactor = Math.Clamp(MathF.Pow(ReferenceMassKg / mass, 0.68f), 0.32f, 1.95f) / strengthDiv;
        float angularInertiaFactor = Math.Clamp(MathF.Pow(ReferenceInertia / inertia, 0.40f), 0.36f, 2.05f) / strengthDiv;

        // One-handed penalty: terrible control without a support hand, escalating sharply on heavier weapons.
        float oneHandSeverity = MathF.Max(1.8f, oneHandBaseMultiplier) * (1f + MathF.Max(0f, mass - 1.3f) * 0.24f);
        float linearGripFactor = twoHanded ? 1f : 1.45f + MathF.Max(0f, mass - 1.3f) * 0.12f;
        float pitchGripFactor = twoHanded ? 1f : oneHandSeverity;
        float yawGripFactor = twoHanded ? 1f : oneHandSeverity * 1.35f;

        float rawBack = MathF.Max(0f, -authoredKick.Z);
        float rawUp = MathF.Max(0f, authoredKick.Y);

        // Front-held biomechanics: arm/shoulder brace converts rearward impulse into upward hop + muzzle climb
        // rather than shoving the weapon straight back into the shooter's chest.
        float backVel = rawBack * 0.28f * linearMassFactor * (twoHanded ? 1f : 1.15f) * adsScale;
        float upVel = MathF.Max(rawUp * 1.85f, rawBack * 0.56f) * linearMassFactor * linearGripFactor * adsScale;
        float sideVel = (authoredKick.X + sideRand * rawBack * (twoHanded ? 0.06f : 0.24f)) * linearMassFactor * adsScale;

        // Bore-over-grip torque lever adds physical upward pitch proportional to bore offset above the wrist.
        float boreTorque = rawBack * (bore / 0.075f) * 1.15f;
        float basePitchRadPerSec = (authoredRise * 0.26f + recoilPitch * 32f + boreTorque) * climbRand;
        float pitchVel = basePitchRadPerSec * angularInertiaFactor * pitchGripFactor * adsScale;

        // Lateral yaw whip & wrist roll twist (mild two-handed, violent one-handed).
        float yawVel = (recoilYaw * 24f + rawBack * 0.35f) * sideRand * angularInertiaFactor * yawGripFactor * adsScale;
        float rollVel = (sideRand * 0.7f + (twoHanded ? 0.12f : 0.55f)) * (recoilPitch * 14f + rawBack * 0.4f)
            * angularInertiaFactor * (twoHanded ? 0.45f : oneHandSeverity * 0.9f) * adsScale;

        return new ShotImpulse(new Vector3(sideVel, upVel, -backVel), pitchVel, yawVel, rollVel);
    }
}
