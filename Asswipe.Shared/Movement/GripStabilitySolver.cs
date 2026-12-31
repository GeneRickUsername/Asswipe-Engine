using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Movement;

/// <summary>Result of a dynamic catch shock-load check when a flailing climber catches a bar/ledge mid-slip.</summary>
public struct DynamicCatchResult
{
    public float ShockLoadNewtons;
    public float ShockBodyWeightMult;
    public bool Caught;
    /// <summary>True when drop speed exceeds human physiological catch tolerance (&gt; ~5.0 m/s): hand only grazes/deflects.</summary>
    public bool ImpossibleToHold;
    /// <summary>Forearm/finger/shoulder strain damage (0 if gentle slip; minor sprain/pulley strain on hard saves or failed tears).</summary>
    public float HandStrainDamage;
    /// <summary>Grip stamina penalty incurred by catching the dynamic shock.</summary>
    public float StaminaShockCost;
}

/// <summary>
/// Stage 5C Biomechanical Grip Stability &amp; Dynamic Shock-Catch Solver grounded in:
/// <list type="bullet">
/// <item>Danion et al. grip force safety margins &amp; forearm blood-flow occlusion fatigue.</item>
/// <item>Human maximal isometric grip ceiling (~1.45-1.75x BW bilateral wrap; ~0.75-0.95x BW unilateral).</item>
/// <item>Leuthäusser / UIAA / FDP annular pulley dynamic shock-load limits during mid-fall catches.</item>
/// </list>
/// </summary>
public static class GripStabilitySolver
{
    /// <summary>Mechanical grip strength multiplier by hold geometry.</summary>
    public static float HoldMultiplier(HoldKind kind) => kind switch
    {
        HoldKind.WrapBar => 1.35f,
        HoldKind.ProximalBrace => 1.20f,
        HoldKind.JugRim => 1.10f,
        HoldKind.ChimneyWall => 1.05f,
        HoldKind.FlatTop => 1.00f,
        HoldKind.LedgeEdge => 0.85f,
        HoldKind.Sloper => 0.45f,
        _ => 0.90f,
    };

    /// <summary>
    /// Computes total holding force capacity (Newtons) across all active 8-contact anchors (hands, feet, knees, elbows),
    /// accounting for limb condition, hold geometry, and forearm occlusion stamina.
    /// </summary>
    public static float ComputeTotalCapacity(
        in ScrambleStateComponent state,
        float massKg,
        float gravity,
        float leftArmFn,
        float rightArmFn,
        float leftLegFn,
        float rightLegFn,
        out float forearmLoadShare)
    {
        float bw = MathF.Max(150f, massKg * MathF.Max(1.0f, gravity));
        float stam = Math.Clamp(state.GripStamina <= 0f && state.LoadRatio <= 0f ? 1f : state.GripStamina, 0.15f, 1.0f);
        float fatigueScale = 0.35f + 0.65f * MathF.Sqrt(stam);

        // Per-hand baseline isometric ceiling: ~0.68x BW per hand -> 2 hands on a WrapBar = ~1.84x BW (~1.35 kN at 75 kg)!
        float capHandL = state.HandL.Valid ? bw * 0.68f * HoldMultiplier(state.HandL.Kind) * Math.Clamp(leftArmFn, 0f, 1f) * fatigueScale : 0f;
        float capHandR = state.HandR.Valid ? bw * 0.68f * HoldMultiplier(state.HandR.Kind) * Math.Clamp(rightArmFn, 0f, 1f) * fatigueScale : 0f;

        // Feet & proximal knee/elbow hooks offload the forearms dramatically (zero finger-flexor occlusion!).
        float capFootL = state.FootL.Valid ? bw * 0.42f * HoldMultiplier(state.FootL.Kind) * Math.Clamp(leftLegFn, 0f, 1f) : 0f;
        float capFootR = state.FootR.Valid ? bw * 0.42f * HoldMultiplier(state.FootR.Kind) * Math.Clamp(rightLegFn, 0f, 1f) : 0f;
        float capKneeL = state.KneeL.Valid ? bw * 0.50f * HoldMultiplier(HoldKind.ProximalBrace) * Math.Clamp(leftLegFn, 0.2f, 1f) : 0f;
        float capKneeR = state.KneeR.Valid ? bw * 0.50f * HoldMultiplier(HoldKind.ProximalBrace) * Math.Clamp(rightLegFn, 0.2f, 1f) : 0f;
        float capElbowL = state.ElbowL.Valid ? bw * 0.44f * HoldMultiplier(HoldKind.ProximalBrace) * Math.Clamp(leftArmFn, 0.2f, 1f) : 0f;
        float capElbowR = state.ElbowR.Valid ? bw * 0.44f * HoldMultiplier(HoldKind.ProximalBrace) * Math.Clamp(rightArmFn, 0.2f, 1f) : 0f;

        float handCap = capHandL + capHandR;
        float nonHandCap = capFootL + capFootR + capKneeL + capKneeR + capElbowL + capElbowR;
        float total = handCap + nonHandCap;
        forearmLoadShare = total > 1f ? handCap / total : 1f;
        return total;
    }

    /// <summary>
    /// Evaluates external forces (gravity - shipAccel + wind + slipstream + blast) against the climber's active 8-contact
    /// grip capacity. Drains forearm stamina under occlusion, updates load ratio, and identifies the lowest-margin limb
    /// to peel free first if external load exceeds holding capacity!
    /// </summary>
    public static void StepExternalForceGrip(
        ref ScrambleStateComponent state,
        Vector3 totalLoadForceWorld,
        Quaternion invCharRot,
        float massKg,
        float gravity,
        float leftArmFn,
        float rightArmFn,
        float leftLegFn,
        float rightLegFn,
        float dt,
        out int peeledLimbIndex)
    {
        peeledLimbIndex = -1;
        if (state.GripStamina <= 0f && state.LoadRatio <= 0f) state.GripStamina = 1f;

        float loadN = totalLoadForceWorld.Length();
        float totalCap = ComputeTotalCapacity(in state, massKg, gravity, leftArmFn, rightArmFn, leftLegFn, rightLegFn, out float forearmShare);

        // Smooth external force vector into char space for visible pendulum body streaming!
        Vector3 loadChar = Vector3.Transform(totalLoadForceWorld, invCharRot);
        float bw = MathF.Max(150f, massKg * MathF.Max(1.0f, gravity));
        Vector3 loadG = loadChar / bw;
        state.ExternalForceChar = Vector3.Lerp(state.ExternalForceChar, loadG, 1f - MathF.Exp(-10f * dt));

        float ratio = totalCap > 10f ? loadN / totalCap : 9.9f;
        state.LoadRatio = ratio;

        // Forearm blood-flow occlusion fatigue: drains quadratically when hands bear heavy ratio > 0.40 without knee/foot relief;
        // recovers smoothly when standing on feet or hooked by knees/elbows inside a truss!
        float handStrain = ratio * forearmShare;
        if (handStrain > 0.40f)
        {
            float excess = handStrain - 0.35f;
            float drain = (0.045f + 0.32f * excess * excess) * dt;
            state.GripStamina = MathF.Max(0f, state.GripStamina - drain);
        }
        else
        {
            float recover = (0.14f + 0.12f * (1f - forearmShare)) * dt;
            state.GripStamina = MathF.Min(1f, state.GripStamina + recover);
        }

        // Progressive peel-off when external force overwhelms grip capacity (ratio > 1.02) or forearm stamina bottoms out!
        if (ratio > 1.02f || state.GripStamina <= 0.01f)
            peeledLimbIndex = FindWeakestActiveContact(in state);
    }

    /// <summary>Returns the lowest-margin active contact (0=HandL, 1=HandR, 2=FootL, 3=FootR) to slip/peel first.</summary>
    public static int FindWeakestActiveContact(in ScrambleStateComponent state)
    {
        // Feet on non-bar holds peel before locked bar-wrap hands; slopers peel before jugs/wraps!
        int bestIdx = -1;
        float lowestScore = float.MaxValue;
        for (int i = 0; i < 4; i++)
        {
            var h = i switch { 0 => state.HandL, 1 => state.HandR, 2 => state.FootL, _ => state.FootR };
            if (!h.Valid) continue;
            float baseBias = i >= 2 ? 0.85f : 1.05f; // Feet tend to lose friction slightly before bar-wrapped hands
            float score = HoldMultiplier(h.Kind) * baseBias;
            if (score < lowestScore)
            {
                lowestScore = score;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    /// <summary>
    /// Evaluates the dynamic shock load of an automatic reflexive flail-to-catch onto a bar/ledge at downward speed <paramref name="dropSpeed"/>.
    /// Formula: F_catch = m*g * (1 + v_drop^2 / (2*g*dy_arm)), with arm/shoulder compliance dy_arm ~ 0.36 m.
    /// </summary>
    public static DynamicCatchResult EvaluateDynamicCatchShock(
        float dropSpeed,
        float massKg,
        float gravity,
        HoldKind holdKind,
        int freeHands,
        float gripStamina,
        bool skillSavePassed)
    {
        float g = MathF.Max(1.0f, gravity);
        float bw = MathF.Max(150f, massKg * g);
        float v = MathF.Max(0f, dropSpeed);
        const float armYieldDist = 0.36f; // Shoulder elevation + eccentric elbow stretch compliance (m)

        float shockMult = 1f + (v * v) / (2f * g * armYieldDist);
        float shockN = bw * shockMult;

        // Maximum dynamic snatch tolerance: ~2.9x BW for 2-hand bar wrap, ~1.7x BW for 1-hand, scaled by hold kind & stamina!
        float handMult = freeHands >= 2 ? 1.0f : freeHands == 1 ? 0.58f : 0f;
        float maxCatchMult = 2.25f * HoldMultiplier(holdKind) * handMult * (0.45f + 0.55f * Math.Clamp(gripStamina, 0.1f, 1f));

        // Physically impossible catch (> ~5.1 m/s free fall or > 4.2x BW shock): involuntary opening of fingers!
        if (v >= 5.1f || shockMult > maxCatchMult * 1.35f || freeHands <= 0)
        {
            return new DynamicCatchResult
            {
                ShockLoadNewtons = shockN,
                ShockBodyWeightMult = shockMult,
                Caught = false,
                ImpossibleToHold = true,
                HandStrainDamage = v >= 3.5f ? Math.Clamp((v - 3.0f) * 3.2f, 2f, 14f) : 0f, // Grazing friction tear
                StaminaShockCost = 0.35f,
            };
        }

        // Marginal high-shock catch (1.7x..maxCatchMult): requires skill save and deals minor finger/pulley strain!
        bool needsSkill = shockMult > maxCatchMult * 0.72f;
        bool caught = !needsSkill || skillSavePassed;
        float strain = shockMult > 2.0f ? Math.Clamp((shockMult - 1.9f) * 5.5f, 0f, 16f) : 0f;
        return new DynamicCatchResult
        {
            ShockLoadNewtons = shockN,
            ShockBodyWeightMult = shockMult,
            Caught = caught,
            ImpossibleToHold = false,
            HandStrainDamage = caught ? strain * 0.65f : strain * 1.15f,
            StaminaShockCost = Math.Clamp(0.14f * shockMult, 0.12f, 0.55f),
        };
    }
}
