using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Mode for pure-procedural Ledge Hang, Ledge Clamber/Mantle, and Exterior 4-Point Climb/Scramble.</summary>
public enum ClamberAnimMode : byte
{
    None = 0,
    LedgeHang = 1,
    LedgeClimb = 2,
    ExteriorClimb = 3,
}

/// <summary>Inputs to the pure-procedural Ledge Hang, Ledge Clamber/Mantle, and Exterior Climb evaluator.</summary>
public struct ParametricClamberInput
{
    public ClamberAnimMode Mode;
    /// <summary>0..1 climb-up progress for LedgeClimb; cumulative shimmy/climb travel for LedgeHang &amp; ExteriorClimb.</summary>
    public float Progress;
    /// <summary>Height of the ledge lip above character root (m) during LedgeHang / LedgeClimb.</summary>
    public float LedgeHeight;
    /// <summary>Horizontal distance from character root to the wall face (m).</summary>
    public float WallDistance;
    /// <summary>When true, uses the exact remaining live ledge lip coordinates relative to the moving root during LedgeClimb!</summary>
    public bool HasLiveLipLocal;
    public float LiveLipLocalY;
    public float LiveLipLocalZ;
    /// <summary>Live pendulum swing / weight shift lean (X = lateral, Y = fore-aft).</summary>
    public Vector2 Tilt;
    /// <summary>Lateral shimmy speed (m/s) during LedgeHang.</summary>
    public float ShimmySpeed;
    /// <summary>True if live 3D holds are provided in character space (from ScrambleStateComponent) — limbs solve directly to them!</summary>
    public bool HasLiveHolds;
    public bool HasHandL, HasHandR, HasFootL, HasFootR;
    public Vector3 LiveHandLChar, LiveHandRChar, LiveFootLChar, LiveFootRChar;

    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float ShoulderHalfWidth;
}

/// <summary>Pure-procedural Ledge Hang, Ledge Clamber/Mantle, and Exterior Climb pose sample in character space.</summary>
public struct ParametricClamberSample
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
/// Pure-procedural biomechanical solver eliminating all "Hand of God" floating during:
/// <list type="bullet">
/// <item><b>LedgeHang</b>: Hands pinned to ledge lip overhead, damped pendulum leg swing, alternating shimmy hands, wall-braced feet.</item>
/// <item><b>LedgeClimb (Clamber / Mantle)</b>: 3-phase biomechanical pull-up -&gt; elbow/chest top-out press + knee/foot step onto lip -&gt; athletic crouch stand-up!</item>
/// <item><b>ExteriorClimb / Scramble</b>: Solves all 4 limbs directly onto live 3D world holds (or rhythmic ladder/wall climbing) with CoM weight shift!</item>
/// </list>
/// </summary>
public static class ParametricClamberAndClimbModel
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

    public static ParametricClamberSample Evaluate(in ParametricClamberInput input)
    {
        if (input.Mode == ClamberAnimMode.None) return default;

        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float wallZ = Math.Clamp(input.WallDistance > 0.15f ? input.WallDistance : 0.34f, 0.22f, 0.65f);

        return input.Mode switch
        {
            ClamberAnimMode.LedgeHang => EvaluateLedgeHang(in input, wallZ, footY, hipX, hipY, shW),
            ClamberAnimMode.LedgeClimb => EvaluateLedgeClimb(in input, wallZ, footY, hipX, hipY, shW),
            _ => EvaluateExteriorClimb(in input, wallZ, footY, hipX, hipY, shW),
        };
    }

    // =========================================================================================================
    // 1. Ledge Hang: Hands gripped on ledge lip overhead, damped pendulum leg swing, alternating shimmy!
    // =========================================================================================================

    private static ParametricClamberSample EvaluateLedgeHang(
        in ParametricClamberInput input, float wallZ, float footY, float hipX, float hipY, float shW)
    {
        float lipY = Math.Clamp(input.LedgeHeight > 1.0f ? input.LedgeHeight : hipY + 0.96f, hipY + 0.62f, hipY + 1.15f);
        float shimmy = input.Progress;
        float shimmyMag = Math.Clamp(MathF.Abs(input.ShimmySpeed) / 1.4f, 0f, 1f);
        float shSin = MathF.Sin(shimmy * 10.5f) * shimmyMag;
        float shCos = MathF.Cos(shimmy * 10.5f) * shimmyMag;

        float swingX = Math.Clamp(input.Tilt.X, -0.65f, 0.65f);
        float swingY = Math.Clamp(input.Tilt.Y, -0.55f, 0.65f);

        Vector3 hip = new(swingX * 0.14f, hipY - 0.08f, -0.08f - swingY * 0.16f);
        float trunkPitch = (8f - swingY * 24f) * Deg;
        float trunkRoll = -swingX * 22f * Deg;
        float spPitch = 6f * Deg;
        float chPitch = 5f * Deg;
        float neckPitch = -26f * Deg; // Looking up over the ledge lip!

        // True out-of-phase alternating hand-over-hand shimmy (NEVER both hands moving at the same time!):
        // Phase 0..0.5: Left hand lifts & steps sideways while Right hand holds pinned on lip!
        // Phase 0.5..1.0: Right hand lifts & steps sideways while Left hand holds pinned on lip!
        float shimDir = MathF.Abs(input.ShimmySpeed) > 0.05f ? MathF.Sign(input.ShimmySpeed) : 1f;
        float shCycle = (MathF.Abs(shimmy) / 0.52f) % 1f;
        bool lSwinging = shimmyMag > 0.08f && shCycle < 0.5f;
        bool rSwinging = shimmyMag > 0.08f && shCycle >= 0.5f;
        float lStep = lSwinging ? shCycle * 2f : 1f - (shCycle - 0.5f) * 2f;
        float rStep = rSwinging ? (shCycle - 0.5f) * 2f : 1f - shCycle * 2f;
        float lArc = lSwinging ? MathF.Sin(lStep * MathF.PI) * shimmyMag : 0f;
        float rArc = rSwinging ? MathF.Sin(rStep * MathF.PI) * shimmyMag : 0f;

        Vector3 handL = new(shW + 0.06f + shimDir * (lStep - 0.5f) * 0.14f * shimmyMag, lipY + 0.065f * lArc, wallZ - 0.03f * lArc);
        Vector3 handR = new(-(shW + 0.06f) + shimDir * (rStep - 0.5f) * 0.14f * shimmyMag, lipY + 0.065f * rArc, wallZ - 0.03f * rArc);

        // Feet actively SHUFFLE across the wall face out-of-phase with the hands (contralateral wall bracing)!
        float wallBrace = MathF.Max(0f, 1f - MathF.Abs(swingY) * 1.4f);
        float baseFootZ = float.Lerp(-0.18f - swingY * 0.36f, wallZ - 0.04f, wallBrace * 0.85f);
        float lfLift = rArc * 0.09f; // Left foot steps while right hand reaches!
        float rfLift = lArc * 0.09f; // Right foot steps while left hand reaches!
        Vector3 footL = new(hipX + 0.05f + swingX * 0.22f + shimDir * (rStep - 0.5f) * 0.16f * shimmyMag, footY + 0.20f + 0.08f * wallBrace + lfLift, baseFootZ - 0.07f * rArc);
        Vector3 footR = new(-(hipX + 0.05f) + swingX * 0.22f + shimDir * (lStep - 0.5f) * 0.16f * shimmyMag, footY + 0.14f + 0.08f * wallBrace + rfLift, baseFootZ - 0.07f * lArc);

        return new ParametricClamberSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = shimDir * (lArc - rArc) * 10f * Deg,
            TrunkRollRad = trunkRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.62f, -0.35f, -0.70f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.62f, -0.35f, -0.70f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.45f, 0.25f, 0.86f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.45f, 0.25f, 0.86f)),
            LeftHandLocked = !lSwinging,
            RightHandLocked = !rSwinging,
            LeftFootLocked = wallBrace > 0.35f && !rSwinging,
            RightFootLocked = wallBrace > 0.35f && !lSwinging,
        };
    }

    // =========================================================================================================
    // 2. Ledge Climb / Clamber (True 3-Phase Mantle: Arm Pull -> Elbow Press & Knee/Foot Step -> Crouch Rise!)
    // =========================================================================================================

    private static ParametricClamberSample EvaluateLedgeClimb(
        in ParametricClamberInput input, float wallZ, float footY, float hipX, float hipY, float shW)
    {
        // Matched to mantle_zoom.png (F1-F11) with 100% smooth, continuous trajectories for BOTH legs:
        // - Phase 1 (0.00..0.38): Pull chest & hips UP cleanly above the lip while feet drive against vertical wall face (F6-F7)
        // - Phase 2 (0.34..0.72): Lean onto supporting RIGHT hand while swinging LEFT leg smoothly WIDE (+0.38 m X) and
        //   planting left foot squarely ON TOP of the ledge lip (below hip height so knee bends naturally ~95°!) (F3/F8-F9)
        // - Phase 3 (0.58..1.00): Roll CoM forward over planted left foot, lift TRAIL RIGHT LEG cleanly UP & OVER the ledge
        //   corner (clearing lipLocalY with zero wall-clipping!), and plant both feet in tactical crouch on top (F10-F11)!
        float u = Math.Clamp(input.Progress, 0f, 1f);
        float p1 = Smoother01(u / 0.36f);
        float pHook = Smoother01((u - 0.24f) / 0.34f);     // 0 -> 1 as Left leg swings wide & plants on ledge top (u=0.24..0.58)
        float pTrail = Smoother01((u - 0.56f) / 0.36f);    // 0 -> 1 as Right trail leg lifts OVER ledge lip & plants on top (u=0.56..0.92)
        float pStand = Smoother01((u - 0.68f) / 0.32f);    // 0 -> 1 final weight transfer & top-out crouch rise
        float hookArc = MathF.Sin(pHook * MathF.PI);       // Peaks at u ~ 0.41 while Left leg clears lip wide to the side
        float trailArc = MathF.Sin(pTrail * MathF.PI);     // Peaks at u ~ 0.74 while Right leg clears lip edge
        float hookHold = pHook * (1f - 0.70f * pStand);    // Wide stance peaks during mantle then narrows smoothly to crouch

        // Exact ledge lip in character-local space: tracks live (LedgeHeight - ClimbRise, LedgeDistance - ClimbForward)
        // so hands & mantling feet lock to the real ledge top on BOTH waist-high boxes and tall 2 m walls!
        float startLipY = input.LedgeHeight > 0.35f ? input.LedgeHeight : hipY + 0.88f;
        float lipLocalY = input.HasLiveLipLocal
            ? MathF.Max(0.02f, input.LiveLipLocalY)
            : float.Lerp(startLipY, 0.02f, Smoother01(u / 0.68f));
        float lipLocalZ = input.HasLiveLipLocal
            ? Math.Clamp(input.LiveLipLocalZ, -0.35f, 0.75f)
            : float.Lerp(wallZ, -0.25f, Smoother01((u - 0.48f) / 0.52f));

        // Pelvis:
        // - Hook phase (u~0.46, mantle_zoom F8): hips stay cleanly ABOVE lipLocalY while leaning weight RIGHT onto right arm!
        // - Step-Over phase (u~0.74, mantle_zoom F10): weight shifts decisively LEFT (+0.09 m) & FORWARD (+0.10 m) over the
        //   planted left weight-bearing foot with hips elevated athletically (NO low symmetric sumo squat!)
        float stepTransfer = Smoother01((u - 0.50f) / 0.28f) * (1f - 0.55f * Smoother01((u - 0.84f) / 0.16f));
        float baseHipY = float.Lerp(hipY - 0.04f, hipY - 0.16f, pHook) + 0.10f * pStand;
        float minMantleHipY = lipLocalY + 0.44f * pHook + 0.14f * pStand;
        float finalHipY = MathF.Max(baseHipY, MathF.Min(hipY + 0.18f, minMantleHipY));
        Vector3 hip = new(
            -0.08f * hookHold * (1f - stepTransfer) + 0.09f * stepTransfer,
            finalHipY,
            float.Lerp(-0.08f, 0.10f, Smoother01((u - 0.28f) / 0.48f)));

        // Torso matches mantle_zoom F8 -> F10:
        // - Hook (F8): heavily rolled RIGHT (-20°) & yawed (-16°) onto supporting right arm so left leg hooks cleanly outside!
        // - Step-Over (F10): drives athletically FORWARD (~34° pelvis + spine/chest) over planted left foot while right hand pushes off!
        float leanRight = hookHold * (1f - 0.65f * stepTransfer);
        float trunkPitch = (12f * (1f - p1) + 28f * MathF.Sin(u * MathF.PI) + 18f * pStand) * Deg;
        float trunkYaw = (-16f * leanRight + 8f * stepTransfer) * Deg;
        float trunkRoll = (-20f * leanRight + 6f * stepTransfer) * Deg;
        float spPitch = (8f + 12f * MathF.Sin(u * MathF.PI) + 4f * stepTransfer) * Deg;
        float chPitch = (6f + 10f * MathF.Sin(u * MathF.PI)) * Deg;
        float neckPitch = -(trunkPitch + spPitch + chPitch) * 0.82f;

        // Asymmetric mantle hands matched to mantle_zoom F8 -> F10:
        // - Right hand plants WIDE & SOLID on the ledge top (right elbow visibly bent outward-up in F8, pushing off to right in F10!)
        // - Left hand plants INBOARD of the hooking left leg in F8 (ZERO arm-through-knee clipping!), then lifts forward-outward in F10!
        float rReach = Smoother01((u - 0.04f) / 0.24f);
        float lReach = Smoother01((u - 0.14f) / 0.22f);
        float rArc = MathF.Sin(Math.Clamp((u - 0.04f) / 0.24f, 0f, 1f) * MathF.PI);
        float lArc = MathF.Sin(Math.Clamp((u - 0.14f) / 0.22f, 0f, 1f) * MathF.PI);
        float lRelease = Smoother01((u - 0.56f) / 0.18f);
        float rRelease = Smoother01((u - 0.86f) / 0.14f);

        // Keep BOTH ledge hands within real arm reach (~0.52 m from pitched/rolled shoulders, never 1.1 m down at ankle height!)
        // and clearly outside the rolled right shoulder so the right bracing elbow reads cleanly in BOTH F8 (Hook) & F10 (Step)!
        float pressY = MathF.Max(finalHipY - 0.20f, lipLocalY + 0.12f);
        Vector3 handROnLip = new(-(shW + 0.34f + 0.08f * leanRight), pressY + 0.06f * rArc, MathF.Max(0.14f, lipLocalZ + 0.16f * rReach));
        Vector3 handLOnLip = new(shW + 0.06f, pressY + 0.04f + 0.06f * lArc, MathF.Max(0.16f, lipLocalZ + 0.22f * lReach));
        Vector3 handR = Vector3.Lerp(handROnLip, hip + new Vector3(-(shW + 0.26f), -0.06f, 0.24f), rRelease);
        Vector3 handL = Vector3.Lerp(handLOnLip, hip + new Vector3(shW + 0.20f, -0.02f, 0.34f), lRelease);

        // Wall-face foot drive in Phase 1 (smoothly fades out before left leg hooks up)
        float shuffleEnv = 1f - Smoother01((u - 0.18f) / 0.14f);
        float shPhase = u * 2.2f * MathF.Tau;
        float shL = MathF.Sin(shPhase) * shuffleEnv;
        float shR = -shL;

        // --- HOOK LEG (Left, mantle_zoom F8 -> F10):
        //     F8 (u~0.46): swings cleanly OUTSIDE the inboard left arm (+0.32 m X) onto the ledge lip!
        //     F10 (u~0.74): planted STURDY & NARROW directly underneath the shifted-left hip (+0.12 m X, +0.22 m Z -> ZERO sumo squat!) ---
        Vector3 leftWallPos = new(
            hipX + 0.04f,
            MathF.Max(footY, finalHipY - 0.72f + 0.08f * shL),
            MathF.Max(0.06f, lipLocalZ - 0.04f - MathF.Max(0f, shL) * 0.06f));
        float leftOnTopX = float.Lerp(hipX + 0.22f, hipX + 0.02f, stepTransfer);
        float leftOnTopY = MathF.Max(footY, lipLocalY + footY);
        float leftOnTopZ = float.Lerp(MathF.Max(0.20f, lipLocalZ + 0.20f), 0.22f, stepTransfer);
        Vector3 leftTopPos = new(leftOnTopX, leftOnTopY, leftOnTopZ);
        Vector3 footL = Vector3.Lerp(leftWallPos, leftTopPos, pHook)
            + new Vector3(0.08f * hookArc, 0.14f * hookArc, -0.02f * hookArc);

        // --- BRACE / TRAIL LEG (Right, mantle_zoom F8 -> F10):
        //     F8 (u~0.46): hangs STRAIGHT DOWN bracing against the wall below right hip!
        //     F10 (u~0.74): TRAILS BEHIND (-0.22 m Z) & LIFTS HIGH OVER THE LIP EDGE (heel tucked up behind glute — ZERO side splay!),
        //     then lands cleanly behind/beside left foot in athletic crouch on top at u=1.0! ---
        Vector3 rightWallPos = new(
            -(hipX + 0.02f),
            MathF.Max(footY, finalHipY - 0.78f + 0.06f * shR),
            MathF.Max(0.02f, lipLocalZ - 0.10f - MathF.Max(0f, shR) * 0.06f));
        Vector3 rightTopPos = new(
            -(hipX + 0.02f),
            MathF.Max(footY, lipLocalY + footY),
            -0.16f);
        float rightClearY = MathF.Max(footY + 0.32f, lipLocalY + footY + 0.32f);
        Vector3 footR = Vector3.Lerp(rightWallPos, rightTopPos, pTrail);
        footR.Y = float.Lerp(footR.Y, MathF.Max(footR.Y, rightClearY), trailArc);
        footR.Z -= 0.18f * trailArc; // Kick trail heel cleanly backward-up while clearing the ledge edge (mantle_zoom F10!)

        // Anatomical knee & elbow poles:
        // - Left knee flares slightly out ONLY during F8 hook, then drives STRICTLY FORWARD (+Z) during F10 weight-bearing step!
        // - Right knee stays STRICTLY FORWARD (+Z) throughout wall brace and trail step-over (ZERO bow-legged squat!).
        // - Right elbow flares clearly OUTWARD-UP so supporting push-off arm reads unmistakably from rear 3/4 view!
        Vector3 leftKneePole = Vector3.Normalize(new Vector3(0.10f + 0.36f * leanRight, 0.36f + 0.22f * hookArc, 0.90f));
        Vector3 rightKneePole = Vector3.Normalize(new Vector3(-0.08f, 0.22f + 0.25f * trailArc, 0.96f));

        return new ParametricClamberSample
        {
            Active = true,
            BlendWeight = 1f,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            TrunkYawRad = trunkYaw + (rArc - lArc) * 6f * Deg,
            TrunkRollRad = trunkRoll,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.75f, 0.38f, -0.54f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.92f, 0.36f, -0.18f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = leftKneePole,
            RightKneePoleChar = rightKneePole,
            LeftHandLocked = lRelease < 0.25f && lArc < 0.25f,
            RightHandLocked = rRelease < 0.25f && rArc < 0.25f,
            LeftFootLocked = pHook > 0.72f,
            RightFootLocked = pTrail > 0.86f,
        };
    }

    // =========================================================================================================
    // 3. Exterior 4-Point Climb & Scramble (Solves Directly Onto Live 3D World Holds!)
    // =========================================================================================================

    private static ParametricClamberSample EvaluateExteriorClimb(
        in ParametricClamberInput input, float wallZ, float footY, float hipX, float hipY, float shW)
    {
        float p = input.Progress;
        float th = p * MathF.Tau;
        float s = MathF.Sin(th);
        float c = MathF.Cos(th);

        float leanX = Math.Clamp(input.Tilt.X, -0.35f, 0.35f);
        float leanY = Math.Clamp(input.Tilt.Y, -0.35f, 0.35f);

        Vector3 hip = new(leanX * 0.16f + (input.HasLiveHolds ? 0f : s * 0.04f), hipY - 0.06f, -0.06f);
        float trunkPitch = (12f + leanY * 18f) * Deg;
        float trunkYaw = (leanX * 22f + (input.HasLiveHolds ? 0f : s * 8f)) * Deg;
        float trunkRoll = -leanX * 16f * Deg;
        float spPitch = 8f * Deg;
        float chPitch = 5f * Deg;
        float neckPitch = -24f * Deg;

        // Default rhythmic wall/ladder climb holds (used if a limb doesn't have a live 3D ScrambleHold)
        Vector3 defHandL = new(shW + 0.08f, hip.Y + 0.54f + 0.18f * s, wallZ);
        Vector3 defHandR = new(-(shW + 0.08f), hip.Y + 0.54f - 0.18f * s, wallZ);
        Vector3 defFootL = new(hipX + 0.06f, footY + 0.28f - 0.18f * s, wallZ - 0.04f);
        Vector3 defFootR = new(-(hipX + 0.06f), footY + 0.28f + 0.18f * s, wallZ - 0.04f);

        Vector3 ClampHold(Vector3 raw, Vector3 center, float maxDist)
        {
            Vector3 d = raw - center;
            float len = d.Length();
            return len > maxDist && len > 1e-4f ? center + d * (maxDist / len) : raw;
        }

        Vector3 shL = hip + new Vector3(shW, 0.44f, 0.04f);
        Vector3 shR = hip + new Vector3(-shW, 0.44f, 0.04f);
        Vector3 hpL = hip + new Vector3(hipX, -0.04f, 0.02f);
        Vector3 hpR = hip + new Vector3(-hipX, -0.04f, 0.02f);

        Vector3 handL = input.HasLiveHolds && input.HasHandL ? ClampHold(input.LiveHandLChar, shL, 0.78f) : defHandL;
        Vector3 handR = input.HasLiveHolds && input.HasHandR ? ClampHold(input.LiveHandRChar, shR, 0.78f) : defHandR;
        Vector3 footL = input.HasLiveHolds && input.HasFootL ? ClampHold(input.LiveFootLChar, hpL, 0.92f) : defFootL;
        Vector3 footR = input.HasLiveHolds && input.HasFootR ? ClampHold(input.LiveFootRChar, hpR, 0.92f) : defFootR;

        return new ParametricClamberSample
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
            LeftHandChar = handL,
            RightHandChar = handR,
            LeftElbowPoleChar = Vector3.Normalize(new Vector3(0.68f, -0.35f, -0.64f)),
            RightElbowPoleChar = Vector3.Normalize(new Vector3(-0.68f, -0.35f, -0.64f)),
            LeftFootChar = footL,
            RightFootChar = footR,
            LeftKneePoleChar = Vector3.Normalize(new Vector3(0.52f, 0.25f, 0.82f)),
            RightKneePoleChar = Vector3.Normalize(new Vector3(-0.52f, 0.25f, 0.82f)),
            LeftHandLocked = input.HasLiveHolds ? input.HasHandL : c >= 0f,
            RightHandLocked = input.HasLiveHolds ? input.HasHandR : c < 0f,
            LeftFootLocked = input.HasLiveHolds ? input.HasFootL : c < 0f,
            RightFootLocked = input.HasLiveHolds ? input.HasFootR : c >= 0f,
        };
    }
}
