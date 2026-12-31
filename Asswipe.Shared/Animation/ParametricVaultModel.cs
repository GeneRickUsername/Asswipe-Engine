using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the Stage 5A biomechanical vault evaluator (Maldonado et al. 2018/2020).</summary>
public struct ParametricVaultInput
{
    public VaultKind Kind;
    /// <summary>Normalized 0..1 progress across the vault.</summary>
    public float Phase;
    /// <summary>Obstacle height (m) above approach floor.</summary>
    public float ObstacleHeight;
    /// <summary>Obstacle depth (m) along travel direction.</summary>
    public float ObstacleDepth;
    /// <summary>Approach speed (m/s).</summary>
    public float EntrySpeed;
    /// <summary>+1 = left hand / left-side lead; -1 = right hand / right-side lead.</summary>
    public float Mirror;

    // Measured skeleton dimensions (m)
    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float ShoulderHalfWidth;
}

/// <summary>
/// Pure-procedural Stage 5A Vault pose sample in character-local space (+Z forward, +Y up, +X left).
/// </summary>
public struct ParametricVaultSample
{
    public bool Active;
    public float BlendWeight;

    public Vector3 HipPosChar;
    public float TrunkPitchRad;
    public float TrunkYawRad;
    public float TrunkRollRad;
    public float SpinePitchRad;
    public float ChestPitchRad;
    public float NeckPitchRad;

    public Vector3 LeftHandChar;
    public Vector3 RightHandChar;
    public Vector3 LeftElbowPoleChar;
    public Vector3 RightElbowPoleChar;

    public Vector3 LeftFootChar;
    public Vector3 RightFootChar;
    public Vector3 LeftKneePoleChar;
    public Vector3 RightKneePoleChar;

    /// <summary>True when left/right hand is firmly planted on the vault obstacle (pinned in world space!).</summary>
    public bool LeftHandLocked;
    public bool RightHandLocked;
    /// <summary>True when left/right foot is planted on top of the obstacle (Safety vault step).</summary>
    public bool LeftFootOnObstacle;
    public bool RightFootOnObstacle;
}

/// <summary>
/// Pure-procedural biomechanical model for all 5 Assassin's Creed / Parkour vaults:
/// Safety, Speed, Kong (Monkey), Lazy, and Dash.
/// Grounded in Maldonado, Souères &amp; Watier (2018/2020) vault kinetics:
/// brief hand pivot contact preserving horizontal CoM momentum with obstacle-height-coupled hip clearance.
/// </summary>
public static class ParametricVaultModel
{
    private const float Deg = MathF.PI / 180f;

    private static float Smooth01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Smoother01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    private static float Bell(float u, float start, float peak, float end)
    {
        if (u <= start || u >= end) return 0f;
        return u < peak ? Smoother01((u - start) / MathF.Max(1e-4f, peak - start))
            : 1f - Smoother01((u - peak) / MathF.Max(1e-4f, end - peak));
    }

    public static ParametricVaultSample Evaluate(in ParametricVaultInput input)
    {
        if (input.Kind == VaultKind.None) return default;

        float u = Math.Clamp(input.Phase, 0f, 1f);
        float s = input.Mirror < 0f ? -1f : 1f; // +1 = left-hand primary, -1 = right-hand primary
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float obsH = Math.Clamp(input.ObstacleHeight > 0.25f ? input.ObstacleHeight : 0.95f, 0.40f, 1.45f);
        float obsD = Math.Clamp(input.ObstacleDepth > 0.05f ? input.ObstacleDepth : 0.55f, 0.10f, 1.75f);

        return input.Kind switch
        {
            VaultKind.Speed => EvaluateSpeed(u, s, obsH, footY, hipX, hipY, shW),
            VaultKind.Kong => EvaluateKong(u, s, obsH, obsD, footY, hipX, hipY, shW),
            VaultKind.Lazy => EvaluateLazy(u, s, obsH, footY, hipX, hipY, shW),
            VaultKind.Dash => EvaluateDash(u, s, obsH, footY, hipX, hipY, shW),
            _ => EvaluateSafety(u, s, obsH, footY, hipX, hipY, shW),
        };
    }

    // =========================================================================================================
    // 1. Speed Vault: Single-hand brief lateral pivot, body banks ~62° sideways, legs scissor flat & fast!
    // =========================================================================================================

    private static ParametricVaultSample EvaluateSpeed(float u, float s, float obsH, float footY, float hipX, float hipY, float shW)
    {
        float clearEnv = Bell(u, 0.05f, 0.48f, 0.96f);
        float plantEnv = Bell(u, 0.08f, 0.40f, 0.72f);
        bool handLocked = u >= 0.14f && u <= 0.66f;

        // Low, momentum-preserving CoM arc: hips lift just enough to clear obsH sideways!
        float hipLift = MathF.Max(0.18f, obsH - hipY + 0.34f) * clearEnv;
        Vector3 hip = new(-s * 0.14f * clearEnv, hipY + hipLift, 0.06f * clearEnv);

        // Torso rolls ~62 deg away from the planted hand so legs slice cleanly past the rail!
        float trunkPitch = (24f * clearEnv + 12f * (1f - clearEnv)) * Deg;
        float trunkRoll = -s * 62f * clearEnv * Deg;
        float trunkYaw = -s * 26f * clearEnv * Deg;
        float spPitch = 10f * clearEnv * Deg;
        float chPitch = 8f * clearEnv * Deg;
        float neckPitch = -22f * clearEnv * Deg;

        // Primary hand (+s) plants firmly on obstacle top directly beside/under shoulder; free hand (-s) drives forward/up for balance!
        Vector3 plantHand = new(s * (shW + 0.10f), obsH + 0.03f, float.Lerp(0.42f, -0.36f, Smooth01((u - 0.10f) / 0.62f)));
        Vector3 freeHand = hip + new Vector3(-s * (shW + 0.24f), 0.18f + 0.22f * clearEnv, 0.34f * clearEnv);

        // Scissor legs: outside leg (-s) leads high/forward, inside leg (+s) tucks slightly behind, both clearing > obsH!
        float clearY = MathF.Max(footY + 0.10f, obsH + 0.16f);
        Vector3 leadFoot = new(-s * (hipX + 0.42f * clearEnv), float.Lerp(footY, clearY + 0.08f, clearEnv), float.Lerp(-0.18f, 0.46f, Smoother01(u)));
        Vector3 trailFoot = new(-s * (hipX + 0.26f * clearEnv), float.Lerp(footY, clearY - 0.04f, clearEnv), float.Lerp(-0.34f, 0.18f, Smoother01(u)));

        return Build(s, hip, trunkPitch, trunkYaw, trunkRoll, spPitch, chPitch, neckPitch,
            plantHand, freeHand, leadFoot, trailFoot,
            plantLocked: handLocked, freeLocked: false, footLeadOnObs: false, footTrailOnObs: false);
    }

    // =========================================================================================================
    // 2. Kong / Monkey Vault (Maldonado et al.): Dual-contact dive -> Both hands pin far edge -> Knees tuck through!
    // =========================================================================================================

    private static ParametricVaultSample EvaluateKong(float u, float s, float obsH, float obsD, float footY, float hipX, float hipY, float shW)
    {
        // Phase 1 (0.00..0.34): Dive reach toward far edge (legs drive back-up, arms reach forward)
        // Phase 2 (0.34..0.72): Hands-only push-through (both hands locked, knees tuck tightly between arms!)
        // Phase 3 (0.72..1.00): Explosive arm repulsion -> hips snap through -> athletic forward landing prep!
        float diveEnv = Bell(u, 0.0f, 0.24f, 0.56f);
        float tuckEnv = Bell(u, 0.30f, 0.58f, 0.90f);
        float exitEnv = Smoother01((u - 0.66f) / 0.34f);
        bool bothHandsLocked = u >= 0.18f && u <= 0.72f;

        float hipLift = MathF.Max(0.26f, obsH - hipY + 0.42f) * Bell(u, 0.04f, 0.54f, 0.98f);
        Vector3 hip = new(0f, hipY + hipLift, 0.14f * tuckEnv);

        // Aggressive horizontal dive pitch (68°) during reach -> snaps upright during exit push-through!
        float trunkPitch = (68f * diveEnv + 38f * tuckEnv + 14f * exitEnv) * Deg;
        float spPitch = (12f * diveEnv + 24f * tuckEnv) * Deg;
        float chPitch = (6f * diveEnv + 14f * tuckEnv) * Deg;
        float neckPitch = -(trunkPitch + spPitch) * 0.68f; // Eyes locked forward on landing zone!

        // Both hands symmetrically wide on the far edge of the obstacle, sweeping from front (+Z) to rear (-Z) as body flies past!
        float handZ = float.Lerp(0.56f + obsD * 0.15f, -0.44f, Smoother01((u - 0.10f) / 0.68f));
        float handY = bothHandsLocked ? obsH + 0.03f : float.Lerp(obsH + 0.04f, hip.Y + 0.18f, exitEnv);
        float handSpread = shW + 0.14f; // Wide enough for both knees to snap cleanly between arms!
        Vector3 handL = new(handSpread, handY, handZ);
        Vector3 handR = new(-handSpread, handY, handZ);

        // Legs: drive high behind during dive -> tuck tightly forward between hands -> extend forward-down for landing!
        float footClearY = MathF.Max(footY + 0.12f, obsH + 0.14f);
        float legY = float.Lerp(footY, footClearY, Bell(u, 0.06f, 0.48f, 0.94f));
        float legZ = -0.58f * diveEnv + 0.24f * tuckEnv + 0.26f * exitEnv;
        Vector3 footL = new(hipX * 0.85f, legY + 0.04f * tuckEnv, legZ + 0.06f);
        Vector3 footR = new(-hipX * 0.85f, legY, legZ - 0.06f);

        return Build(1f, hip, trunkPitch, 0f, 0f, spPitch, chPitch, neckPitch,
            handL, handR, footL, footR,
            plantLocked: bothHandsLocked, freeLocked: bothHandsLocked, footLeadOnObs: false, footTrailOnObs: false);
    }

    // =========================================================================================================
    // 3. Lazy Vault: Oblique approach with sequential overlapping near-hand -> inside-leg -> outside-hand transfer!
    // =========================================================================================================

    private static ParametricVaultSample EvaluateLazy(float u, float s, float obsH, float footY, float hipX, float hipY, float shW)
    {
        float clearEnv = Bell(u, 0.05f, 0.50f, 0.96f);
        bool nearHandLocked = u >= 0.10f && u <= 0.58f;
        bool farHandLocked = u >= 0.44f && u <= 0.86f; // Overlapping hand handoff (0.44..0.58)!

        float hipLift = MathF.Max(0.20f, obsH - hipY + 0.30f) * clearEnv;
        Vector3 hip = new(-s * 0.10f * clearEnv, hipY + hipLift, 0.04f * clearEnv);

        // Seated/reclined sideways glide across the rail!
        float trunkPitch = (-14f * clearEnv + 16f * (1f - clearEnv)) * Deg;
        float trunkYaw = -s * 54f * clearEnv * Deg;
        float trunkRoll = -s * 34f * clearEnv * Deg;
        float spPitch = 8f * clearEnv * Deg;
        float chPitch = 6f * clearEnv * Deg;
        float neckPitch = 10f * clearEnv * Deg;

        // Near hand (+s) plants first and sweeps behind; far hand (-s) catches as hips clear and pushes out!
        Vector3 nearHand = nearHandLocked
            ? new Vector3(s * (shW + 0.12f), obsH + 0.03f, float.Lerp(0.36f, -0.30f, Smoother01((u - 0.10f) / 0.48f)))
            : hip + new Vector3(s * (shW + 0.18f), 0.10f, 0.24f);
        Vector3 farHand = farHandLocked
            ? new Vector3(-s * (shW + 0.10f), obsH + 0.03f, float.Lerp(0.26f, -0.38f, Smoother01((u - 0.44f) / 0.42f)))
            : hip + new Vector3(-s * (shW + 0.20f), 0.14f, 0.26f);

        // Sequential scissor legs: inside leg (+s) swings over first (peak at u=0.38), outside leg (-s) follows (peak at u=0.62)!
        float clearY = MathF.Max(footY + 0.10f, obsH + 0.14f);
        float insideLift = Bell(u, 0.04f, 0.38f, 0.84f);
        float outsideLift = Bell(u, 0.20f, 0.62f, 0.96f);
        Vector3 insideFoot = new(-s * (hipX + 0.28f * insideLift), float.Lerp(footY, clearY, insideLift), float.Lerp(-0.15f, 0.42f, Smoother01(u)));
        Vector3 outsideFoot = new(-s * (hipX + 0.16f * outsideLift), float.Lerp(footY, clearY, outsideLift), float.Lerp(-0.34f, 0.22f, Smoother01((u - 0.14f) / 0.86f)));

        return Build(s, hip, trunkPitch, trunkYaw, trunkRoll, spPitch, chPitch, neckPitch,
            nearHand, farHand, insideFoot, outsideFoot,
            plantLocked: nearHandLocked, freeLocked: farHandLocked, footLeadOnObs: false, footTrailOnObs: false);
    }

    // =========================================================================================================
    // 4. Dash Vault: Feet-first launch over rail -> Late dual-hand clearance push behind hips!
    // =========================================================================================================

    private static ParametricVaultSample EvaluateDash(float u, float s, float obsH, float footY, float hipX, float hipY, float shW)
    {
        float flightEnv = Bell(u, 0.04f, 0.44f, 0.94f);
        float pushEnv = Bell(u, 0.42f, 0.64f, 0.88f);
        bool handsLocked = u >= 0.46f && u <= 0.80f;

        float hipLift = MathF.Max(0.24f, obsH - hipY + 0.36f) * flightEnv;
        Vector3 hip = new(0f, hipY + hipLift, 0.08f * flightEnv);

        // Leaning BACK feet-first as legs shoot over the rail -> snaps forward as rear hands push off!
        float trunkPitch = (-26f * Bell(u, 0.05f, 0.36f, 0.72f) + 18f * Smoother01((u - 0.62f) / 0.38f)) * Deg;
        float spPitch = 14f * flightEnv * Deg;
        float chPitch = 10f * flightEnv * Deg;
        float neckPitch = 14f * Bell(u, 0.05f, 0.40f, 0.80f) * Deg;

        // Feet shoot far forward (+Z) above obsH FIRST!
        float clearY = MathF.Max(footY + 0.12f, obsH + 0.16f);
        Vector3 footL = new(hipX, float.Lerp(footY, clearY, flightEnv), float.Lerp(0.10f, 0.62f, Bell(u, 0.02f, 0.42f, 0.95f)) + 0.14f);
        Vector3 footR = new(-hipX, float.Lerp(footY, clearY - 0.04f, flightEnv), float.Lerp(-0.04f, 0.52f, Bell(u, 0.02f, 0.42f, 0.95f)) + 0.10f);

        // Hands reach behind the hips onto the rear edge late (u = 0.46..0.80) for clearance repulsion!
        Vector3 handL = handsLocked
            ? new Vector3(shW + 0.10f, obsH + 0.03f, float.Lerp(-0.08f, -0.44f, Smoother01((u - 0.46f) / 0.34f)))
            : hip + new Vector3(shW + 0.16f, 0.12f * (1f - pushEnv), float.Lerp(0.28f, 0.20f, u));
        Vector3 handR = handsLocked
            ? new Vector3(-(shW + 0.10f), obsH + 0.03f, float.Lerp(-0.08f, -0.44f, Smoother01((u - 0.46f) / 0.34f)))
            : hip + new Vector3(-(shW + 0.16f), 0.12f * (1f - pushEnv), float.Lerp(0.28f, 0.20f, u));

        return Build(1f, hip, trunkPitch, 0f, 0f, spPitch, chPitch, neckPitch,
            handL, handR, footL, footR,
            plantLocked: handsLocked, freeLocked: handsLocked, footLeadOnObs: false, footTrailOnObs: false);
    }

    // =========================================================================================================
    // 5. Safety / Step Vault: Plant 1 hand + opposite foot directly on obstacle top, thread trailing leg through!
    // =========================================================================================================

    private static ParametricVaultSample EvaluateSafety(float u, float s, float obsH, float footY, float hipX, float hipY, float shW)
    {
        float mountEnv = Bell(u, 0.04f, 0.48f, 0.96f);
        bool handLocked = u >= 0.14f && u <= 0.72f;
        bool footStepLocked = u >= 0.22f && u <= 0.70f;

        float hipLift = MathF.Max(0.22f, obsH - hipY + 0.38f) * mountEnv;
        Vector3 hip = new(-s * 0.06f * mountEnv, hipY + hipLift, 0.04f * mountEnv);

        float trunkPitch = (28f * mountEnv + 8f * (1f - mountEnv)) * Deg;
        float trunkYaw = -s * 22f * mountEnv * Deg;
        float trunkRoll = -s * 14f * mountEnv * Deg;
        float spPitch = 14f * mountEnv * Deg;
        float chPitch = 10f * mountEnv * Deg;
        float neckPitch = -20f * mountEnv * Deg;

        // Primary hand (+s) + opposite foot (-s) plant firmly on obstacle top; trailing foot (+s) threads cleanly forward through the gap!
        Vector3 plantHand = handLocked
            ? new Vector3(s * (shW + 0.12f), obsH + 0.03f, float.Lerp(0.32f, -0.26f, Smoother01((u - 0.14f) / 0.58f)))
            : hip + new Vector3(s * (shW + 0.14f), 0.04f, 0.26f);
        Vector3 freeHand = hip + new Vector3(-s * (shW + 0.20f), 0.16f * mountEnv, 0.28f * mountEnv);

        Vector3 stepFoot = footStepLocked
            ? new Vector3(-s * (hipX + 0.10f), obsH + footY * 0.55f, float.Lerp(0.24f, -0.24f, Smoother01((u - 0.22f) / 0.48f)))
            : new Vector3(-s * hipX, float.Lerp(footY, obsH + footY * 0.55f, mountEnv), float.Lerp(-0.18f, 0.24f, Smoother01(u)));

        // Trailing foot (+s) threads smoothly between planted hand (+s) and planted foot (-s) to step off first!
        float threadY = MathF.Max(footY, obsH + 0.06f);
        Vector3 threadFoot = new(s * (hipX * 0.5f), float.Lerp(footY, threadY, Bell(u, 0.18f, 0.56f, 0.92f)), float.Lerp(-0.36f, 0.48f, Smoother01(u)));

        return Build(s, hip, trunkPitch, trunkYaw, trunkRoll, spPitch, chPitch, neckPitch,
            plantHand, freeHand, stepFoot, threadFoot,
            plantLocked: handLocked, freeLocked: false, footLeadOnObs: footStepLocked, footTrailOnObs: false);
    }

    private static ParametricVaultSample Build(
        float sideSign, Vector3 hip, float tPitch, float tYaw, float tRoll,
        float spPitch, float chPitch, float neckPitch,
        Vector3 handPrimary, Vector3 handSecondary, Vector3 footLead, Vector3 footTrail,
        bool plantLocked, bool freeLocked, bool footLeadOnObs, bool footTrailOnObs)
    {
        Vector3 kneePoleL = Vector3.Normalize(new Vector3(0.20f, 0.32f, 0.92f));
        Vector3 kneePoleR = Vector3.Normalize(new Vector3(-0.20f, 0.32f, 0.92f));
        Vector3 elbowPoleL = Vector3.Normalize(new Vector3(0.55f, -0.25f, -0.78f));
        Vector3 elbowPoleR = Vector3.Normalize(new Vector3(-0.55f, -0.25f, -0.78f));

        bool leftPrimary = sideSign > 0f;
        return new ParametricVaultSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = tPitch,
            TrunkYawRad = tYaw,
            TrunkRollRad = tRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = leftPrimary ? handPrimary : handSecondary,
            RightHandChar = leftPrimary ? handSecondary : handPrimary,
            LeftElbowPoleChar = elbowPoleL,
            RightElbowPoleChar = elbowPoleR,
            LeftFootChar = leftPrimary ? footTrail : footLead,
            RightFootChar = leftPrimary ? footLead : footTrail,
            LeftKneePoleChar = kneePoleL,
            RightKneePoleChar = kneePoleR,
            LeftHandLocked = leftPrimary ? plantLocked : freeLocked,
            RightHandLocked = leftPrimary ? freeLocked : plantLocked,
            LeftFootOnObstacle = leftPrimary ? footTrailOnObs : footLeadOnObs,
            RightFootOnObstacle = leftPrimary ? footLeadOnObs : footTrailOnObs,
        };
    }
}
