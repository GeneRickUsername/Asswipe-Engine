using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the Stage 5B physical pendulum pole-swing, laché, corner-whip, and vertical pole climb model.</summary>
public struct ParametricPoleSwingInput
{
    public PoleActionKind Kind;
    /// <summary>Horizontal bar pendulum angle (rad: negative = behind bar, 0 = dead bottom, positive = forward upswing) or climb/kip phase.</summary>
    public float SwingAngleRad;
    /// <summary>Pendulum angular velocity (rad/s) for kip arch-to-hollow timing or corner-whip centrifugal bank.</summary>
    public float AngularVelRad;
    /// <summary>+1 = pole on character's LEFT (+X); -1 = pole on character's RIGHT (-X).</summary>
    public float PoleSide;
    /// <summary>Cumulative climb/slide travel (m) for VerticalPoleClimb alternating arm+knee strokes.</summary>
    public float ClimbTravel;
    /// <summary>Normalized 0..1 progress for HorizontalKipUp.</summary>
    public float KipPhase;

    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float ShoulderHalfWidth;
}

/// <summary>Pure-procedural Stage 5B Pole Swing / Laché / Vertical Pole Climb sample in character-local space.</summary>
public struct ParametricPoleSwingSample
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

    public bool LeftHandLocked;
    public bool RightHandLocked;
    public bool LeftFootLocked;
    public bool RightFootLocked;
}

/// <summary>
/// Pure-procedural Stage 5B Pole Swinging &amp; Brachiation model grounded in:
/// Fukuda / Kod*Lab / AcroMonk / SwingBot underactuated pendulum dynamics &amp; gymnastic bar-kip biomechanics.
/// Supports:
/// <list type="bullet">
/// <item><see cref="PoleActionKind.HorizontalSwing"/>: Overhead bar pendulum with active arch-to-hollow kip pumping.</item>
/// <item><see cref="PoleActionKind.HorizontalKipUp"/>: Dynamic bar kip / muscle-up transitioning onto top of beam.</item>
/// <item><see cref="PoleActionKind.VerticalCornerWhip"/>: One-arm AC corner whip with centrifugal outward body bank.</item>
/// <item><see cref="PoleActionKind.VerticalPoleClimb"/> / <see cref="PoleActionKind.VerticalPoleSlide"/>: Alternating arm pulls + knee/instep pole clamp.</item>
/// </list>
/// </summary>
public static class ParametricPoleSwingModel
{
    private const float Deg = MathF.PI / 180f;

    private static float Smoother01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    public static ParametricPoleSwingSample Evaluate(in ParametricPoleSwingInput input)
    {
        if (input.Kind == PoleActionKind.None) return default;

        float s = input.PoleSide < 0f ? -1f : 1f; // +1 = pole on LEFT (+X), -1 = pole on RIGHT (-X)
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;

        return input.Kind switch
        {
            PoleActionKind.HorizontalKipUp => EvaluateHorizontalKipUp(input.KipPhase, footY, hipX, hipY, shW),
            PoleActionKind.VerticalCornerWhip => EvaluateVerticalCornerWhip(input.AngularVelRad, s, footY, hipX, hipY, shW),
            PoleActionKind.VerticalPoleClimb => EvaluateVerticalPoleClimb(input.ClimbTravel, sliding: false, footY, hipX, hipY, shW),
            PoleActionKind.VerticalPoleSlide => EvaluateVerticalPoleClimb(input.ClimbTravel, sliding: true, footY, hipX, hipY, shW),
            _ => EvaluateHorizontalSwing(input.SwingAngleRad, input.AngularVelRad, footY, hipX, hipY, shW),
        };
    }

    // =========================================================================================================
    // 1. Overhead Horizontal Bar Swing & Laché (Arch on backswing -> Hollow pike through bottom -> Whip forward!)
    // =========================================================================================================

    private static ParametricPoleSwingSample EvaluateHorizontalSwing(
        float phi, float omega, float footY, float hipX, float hipY, float shW)
    {
        float ang = Math.Clamp(phi, -1.35f, 1.35f);
        // Active kip pumping: arch open when swinging down/back; snap into hollow pike when driving forward-up!
        float forwardDrive = Math.Clamp(omega / 4.0f, -1f, 1f);
        float hollow = Math.Clamp(ang * 0.7f + forwardDrive * 0.55f, -1f, 1f); // +1 hollow pike, -1 extended arch

        // Bar sits overhead in char-space at Y = hipY + 1.05m! Pelvis swings slightly under the hands.
        float barY = hipY + 1.05f;
        Vector3 hip = new(0f, hipY + 0.06f * MathF.Abs(ang), MathF.Sin(ang) * 0.12f);

        // Trunk pitches smoothly along the pendulum tangent (-ang pitches feet forward on upswing, back on backswing!)
        float trunkPitch = (-ang * 0.78f - 10f * Deg * hollow);
        float spPitch = 14f * Deg * hollow;
        float chPitch = 10f * Deg * hollow;
        float neckPitch = -(trunkPitch * 0.45f) - 10f * Deg;

        // Both hands stay firmly wrapped around the horizontal bar overhead!
        float gripSpread = shW + 0.05f;
        float barZ = -MathF.Sin(ang) * 0.32f;
        Vector3 handL = new(gripSpread, barY - 0.05f * MathF.Abs(ang), barZ);
        Vector3 handR = new(-gripSpread, barY - 0.05f * MathF.Abs(ang), barZ);

        // Legs lag behind the torso (2-link whip!) and tuck forward during hollow upswing for angular momentum conservation!
        float legLag = -ang * 0.42f + 0.38f * hollow;
        float legZ = MathF.Sin(legLag) * 0.78f + 0.24f * MathF.Max(0f, hollow);
        float legY = MathF.Max(footY, hip.Y - MathF.Cos(legLag) * 0.82f + 0.18f * MathF.Max(0f, hollow));
        Vector3 footL = new(hipX * 0.90f, legY + 0.03f, legZ + 0.04f);
        Vector3 footR = new(-hipX * 0.90f, legY - 0.03f, legZ - 0.04f);

        return new ParametricPoleSwingSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = 0f,
            TrunkRollRad = 0f,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.42f, -0.35f, 0.84f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.42f, -0.35f, 0.84f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.14f, 0.35f, 0.92f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.14f, 0.35f, 0.92f)),
            LeftHandLocked = true,
            RightHandLocked = true,
            LeftFootLocked = false,
            RightFootLocked = false,
        };
    }

    // =========================================================================================================
    // 2. Gymnastic Bar Kip-Up / Muscle-Up: Pull hips up to bar -> press shoulders over -> crouch on beam!
    // =========================================================================================================

    private static ParametricPoleSwingSample EvaluateHorizontalKipUp(float phase, float footY, float hipX, float hipY, float shW)
    {
        float u = Math.Clamp(phase, 0f, 1f);
        float pull = Smoother01(u / 0.55f);
        float press = Smoother01((u - 0.45f) / 0.55f);

        Vector3 hip = new(0f, float.Lerp(hipY - 0.10f, hipY - 0.24f, press), float.Lerp(-0.12f, 0.16f, press));
        float trunkPitch = float.Lerp(-18f, 34f, pull) * (1f - 0.35f * press) * Deg;
        float spPitch = (18f * (1f - press) + 16f * press) * Deg;
        float chPitch = 12f * Deg;
        float neckPitch = -(trunkPitch + spPitch) * 0.65f;

        // Hands transition from overhead hang down to waist-level press on the bar!
        float handY = float.Lerp(hipY + 0.95f, hipY - 0.18f, Smoother01(u));
        float handZ = float.Lerp(0.14f, 0.22f, press);
        Vector3 handL = new(shW + 0.05f, handY, handZ);
        Vector3 handR = new(-(shW + 0.05f), handY, handZ);

        // Knees drive high to chest on pull, then feet plant cleanly onto the beam top!
        float legTuck = MathF.Sin(u * MathF.PI);
        Vector3 footL = new(hipX, footY + 0.34f * legTuck, float.Lerp(0.28f, 0.04f, press));
        Vector3 footR = new(-hipX, footY + 0.28f * legTuck, float.Lerp(0.18f, -0.06f, press));

        return new ParametricPoleSwingSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = 0f,
            TrunkRollRad = 0f,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.65f, 0.25f, -0.72f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.65f, 0.25f, -0.72f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.18f, 0.35f, 0.92f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.18f, 0.35f, 0.92f)),
            LeftHandLocked = u < 0.92f,
            RightHandLocked = u < 0.92f,
            LeftFootLocked = press > 0.72f,
            RightFootLocked = press > 0.72f,
        };
    }

    // =========================================================================================================
    // 3. Vertical Corner Pole Whip (AC 90°/180° swing around vertical pole under centrifugal acceleration!)
    // =========================================================================================================

    private static ParametricPoleSwingSample EvaluateVerticalCornerWhip(
        float omega, float poleSide, float footY, float hipX, float hipY, float shW)
    {
        // Centrifugal factor 0..1 from angular speed around vertical pole
        float cent = Math.Clamp(MathF.Abs(omega) / 9.5f, 0.25f, 1.0f);
        // Pole sits on side `poleSide` (+1 = LEFT/+X, -1 = RIGHT/-X) at X = poleSide * 0.42m!
        // Body banks OUTWARD (-poleSide) by 32..60 deg under centrifugal pull!
        Vector3 hip = new(-poleSide * 0.14f * cent, hipY + 0.08f * cent, 0.04f);

        float trunkPitch = (12f + 14f * cent) * Deg;
        float trunkRoll = -poleSide * (28f + 32f * cent) * Deg;
        float trunkYaw = poleSide * 18f * Deg;
        float spPitch = 10f * Deg;
        float chPitch = 6f * Deg;
        float neckPitch = -16f * Deg;

        // Pole-side hand wraps firmly onto vertical pole; outer arm extends outward/forward for rotational balance!
        Vector3 poleHand = new(poleSide * 0.40f, hip.Y + 0.46f, 0.16f);
        Vector3 outerHand = hip + new Vector3(-poleSide * (shW + 0.38f), 0.24f, 0.28f);

        // Legs whip outward & slightly behind along the tangent trajectory!
        Vector3 innerFoot = new(-poleSide * (0.28f + 0.26f * cent), footY + 0.28f + 0.24f * cent, -0.22f);
        Vector3 outerFoot = new(-poleSide * (0.42f + 0.32f * cent), footY + 0.38f + 0.26f * cent, 0.14f);

        bool poleLeft = poleSide > 0f;
        return new ParametricPoleSwingSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = trunkYaw,
            TrunkRollRad = trunkRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = poleLeft ? poleHand : outerHand,
            RightHandChar = poleLeft ? outerHand : poleHand,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.50f, -0.35f, -0.78f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.50f, -0.35f, -0.78f)),
            LeftFootChar = poleLeft ? innerFoot : outerFoot,
            RightFootChar = poleLeft ? outerFoot : innerFoot,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(-poleSide * 0.45f, 0.32f, 0.84f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-poleSide * 0.45f, 0.32f, 0.84f)),
            LeftHandLocked = poleLeft,
            RightHandLocked = !poleLeft,
            LeftFootLocked = false,
            RightFootLocked = false,
        };
    }

    // =========================================================================================================
    // 4. Vertical Pole Climb & Tactical Fireman Slide (Alternating arm pulls + knee/instep clamp on pole!)
    // =========================================================================================================

    private static ParametricPoleSwingSample EvaluateVerticalPoleClimb(
        float climbTravel, bool sliding, float footY, float hipX, float hipY, float shW)
    {
        float poleZ = 0.24f; // Vertical pole directly in front of chest/groin (+Z)
        if (sliding)
        {
            Vector3 hipS = new(0f, hipY - 0.04f, -0.04f);
            // Both hands loosely guide the pole at chest/head height; knees & insteps clamp diagonally around the pole!
            return new ParametricPoleSwingSample
            {
                Active = true,
                BlendWeight = 1f,
                HipPosChar = hipS,
                TrunkPitchRad = 8f * Deg,
                TrunkYawRad = 0f,
                TrunkRollRad = 0f,
                SpinePitchRad = 6f * Deg,
                ChestPitchRad = 4f * Deg,
                NeckPitchRad = -10f * Deg,
                LeftHandChar = new Vector3(0.05f, hipS.Y + 0.62f, poleZ),
                RightHandChar = new Vector3(-0.05f, hipS.Y + 0.48f, poleZ),
                LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.70f, -0.35f, -0.62f)),
                RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.70f, -0.35f, -0.62f)),
                // Cross-instep pole friction wrap!
                LeftFootChar = new Vector3(-0.04f, footY + 0.22f, poleZ + 0.04f),
                RightFootChar = new Vector3(0.04f, footY + 0.14f, poleZ - 0.04f),
                LeftKneePoleChar = Vector3.Normalize(new Vector3(0.55f, 0.20f, 0.81f)),
                RightKneePoleChar = Vector3.Normalize(new Vector3(-0.55f, 0.20f, 0.81f)),
                LeftHandLocked = true,
                RightHandLocked = true,
                LeftFootLocked = true,
                RightFootLocked = true,
            };
        }

        // Rhythmic alternating hand-over-hand pull paired with knee/shin clamp surge!
        float p = (climbTravel / 0.68f) % 1f;
        if (p < 0f) p += 1f;
        float theta = p * MathF.Tau;
        float s = MathF.Sin(theta);
        float c = MathF.Cos(theta);

        Vector3 hip = new(s * 0.03f, hipY - 0.06f + 0.05f * MathF.Abs(s), -0.05f);
        float handLY = hip.Y + 0.62f + 0.22f * s;
        float handRY = hip.Y + 0.62f - 0.22f * s;
        // Knees & insteps draw up tight around the pole while hands lock, then extend down to boost hips up!
        float kneeCycle = MathF.Sin(theta - 0.7f);
        float footLY = footY + 0.28f + 0.20f * kneeCycle;
        float footRY = footY + 0.22f + 0.20f * kneeCycle;

        return new ParametricPoleSwingSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = 12f * Deg,
            TrunkYawRad = s * 8f * Deg,
            TrunkRollRad = 0f,
            SpinePitchRad = 8f * Deg,
            ChestPitchRad = 6f * Deg,
            NeckPitchRad = -24f * Deg,
            LeftHandChar = new Vector3(0.05f, handLY, poleZ),
            RightHandChar = new Vector3(-0.05f, handRY, poleZ),
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.72f, -0.35f, -0.60f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.72f, -0.35f, -0.60f)),
            LeftFootChar = new Vector3(0.04f, footLY, poleZ + 0.03f),
            RightFootChar = new Vector3(-0.04f, footRY, poleZ - 0.03f),
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.60f, 0.25f, 0.76f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.60f, 0.25f, 0.76f)),
            LeftHandLocked = c >= 0f,
            RightHandLocked = c < 0f,
            LeftFootLocked = kneeCycle < 0.2f,
            RightFootLocked = kneeCycle < 0.2f,
        };
    }
}
