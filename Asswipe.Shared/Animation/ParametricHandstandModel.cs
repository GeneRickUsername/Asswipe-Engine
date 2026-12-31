using System.Numerics;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the purely effector-driven somersault-to-handstand &amp; balance model.</summary>
public struct ParametricHandstandInput
{
    public HandstandPhase Phase;
    public float PhaseTime;
    public Vector2 BalanceTilt;
    public Vector2 BalanceTiltVel;
    /// <summary>Measured skeleton rest dimensions (m) so arms stay straight vertical and head clears the floor cleanly!</summary>
    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float LegLength;
    public float TorsoLength;
    public float ArmLength;
    public float ShoulderHalfWidth;
    public float HeadFromShoulder;
}

/// <summary>
/// Pure 6-effector output (Hips + Head + Hand.L/R + Foot.L/R + anatomical poles) in character space
/// (+X left, +Y up, +Z forward, Y = 0 ground), solved directly by FABRIKSolverSystem!
/// </summary>
public struct ParametricHandstandSample
{
    public Vector3 HipPos;
    public float HipPitchRad;
    public float HipRollRad;

    public Vector3 HeadTarget;
    public Vector3 LeftHandTarget;
    public Vector3 RightHandTarget;
    public Vector3 LeftElbowPole;
    public Vector3 RightElbowPole;

    public Vector3 LeftFootTarget;
    public Vector3 RightFootTarget;
    public Vector3 LeftKneePole;
    public Vector3 RightKneePole;

    public bool HandsPlanted;
    public bool FeetPlanted;
    public float PhaseProgress;
}

/// <summary>
/// Pure-math, skeleton-measured effector-driven somersault-to-handstand &amp; balance model.
/// Computes exact vertical shoulder, hip, head, and foot heights from the rig's real <c>ArmLength</c> + <c>TorsoLength</c>
/// + <c>LegLength</c> so hands support straight vertical arms and the head hangs cleanly ~40+ cm clear of the floor!
/// </summary>
public static class ParametricHandstandModel
{
    private const float Deg = MathF.PI / 180f;

    /// <summary>Default floor hand-plant distance ahead (+Z) and wrist height above floor (+Y).</summary>
    public const float HandMidZ = 0.56f;
    public const float PalmFloorY = 0.055f;
    public static readonly Vector3 LeftHandFloorAnchor = new(0.19f, PalmFloorY, HandMidZ);
    public static readonly Vector3 RightHandFloorAnchor = new(-0.19f, PalmFloorY, HandMidZ);

    private static float Smoother01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    public static ParametricHandstandSample Evaluate(in ParametricHandstandInput input)
    {
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float legLen = input.LegLength > 0.40f ? input.LegLength : 0.86f;
        float torsoLen = input.TorsoLength > 0.25f ? input.TorsoLength : 0.50f;
        float armLen = input.ArmLength > 0.30f ? input.ArmLength : 0.58f;
        float shWidth = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float headOff = input.HeadFromShoulder > 0.10f ? input.HeadFromShoulder : 0.22f;

        // Exact floor hand-plant positions directly beneath shoulder width!
        Vector3 leftFloor = new(shWidth + 0.015f, PalmFloorY, HandMidZ);
        Vector3 rightFloor = new(-(shWidth + 0.015f), PalmFloorY, HandMidZ);

        // Exact vertical handstand stack derived from real bone lengths:
        // Floor (0) -> Wrist (0.055) -> Straight Arm (~0.94 * armLen) -> Shoulders -> Torso (~0.96 * torsoLen) -> Hips -> Legs -> Feet!
        float invShoulderY = PalmFloorY + armLen * 0.94f;               // ~0.60 m (arms straight & vertical, NOT crushed!)
        float invHipY = invShoulderY + torsoLen * 0.96f;                // ~1.08 - 1.16 m!
        float invHeadY = MathF.Max(0.32f, invShoulderY - headOff * 0.72f); // ~0.44 m (clearly off the floor!)
        float invFootY = invHipY + legLen * 0.96f;                      // ~1.92 - 2.00 m!

        Vector3 standFootL = new(hipX, footY, -0.02f);
        Vector3 standFootR = new(-hipX, footY, -0.02f);
        Vector3 standHandL = new(shWidth + 0.05f, hipY - 0.08f, 0.06f);
        Vector3 standHandR = new(-(shWidth + 0.05f), hipY - 0.08f, 0.06f);
        Vector3 standHip = new(0f, hipY, 0f);
        Vector3 standHead = new(0f, hipY + torsoLen + headOff, 0.03f);

        // True M-Arch / Bridge Arch (Feet planted behind, Hips high in middle, Hands planted ahead on floor!):
        Vector3 archHip = new(0f, hipY * 0.86f, HandMidZ * 0.44f);
        float archPitch = 78f * Deg;
        Vector3 archHead = new(0f, invShoulderY + 0.08f, HandMidZ + 0.04f);

        Vector3 invHip = new(0f, invHipY, HandMidZ);
        float invPitch = 180f * Deg;
        Vector3 invHead = new(0f, invHeadY, HandMidZ);
        Vector3 invFootL = new(hipX, invFootY, HandMidZ);
        Vector3 invFootR = new(-hipX, invFootY, HandMidZ);

        Vector3 hipPos = standHip;
        float hipPitch = 0f;
        float hipRoll = 0f;
        Vector3 headPos = standHead;
        Vector3 handL = standHandL;
        Vector3 handR = standHandR;
        Vector3 footL = standFootL;
        Vector3 footR = standFootR;
        bool handsPlanted = false;
        bool feetPlanted = true;
        float progress = 0f;

        switch (input.Phase)
        {
            case HandstandPhase.ArchPlant:
            {
                progress = Math.Clamp(input.PhaseTime / 0.34f, 0f, 1f);
                float s = Smoother01(progress);
                // Keep hips elevated as hands reach down to form a clean M-arch with feet planted behind!
                float dip = MathF.Sin(progress * MathF.PI) * 0.05f;
                hipPos = Vector3.Lerp(standHip, archHip, s) - Vector3.UnitY * dip;
                hipPitch = float.Lerp(0f, archPitch, s);
                headPos = Vector3.Lerp(standHead, archHead, s);

                float handReach = Smoother01(progress / 0.85f);
                float arcLift = MathF.Sin(handReach * MathF.PI) * 0.12f;
                handL = Vector3.Lerp(standHandL, leftFloor, handReach) + new Vector3(0.02f * arcLift, arcLift, 0.08f * arcLift);
                handR = Vector3.Lerp(standHandR, rightFloor, handReach) + new Vector3(-0.02f * arcLift, arcLift, 0.08f * arcLift);
                footL = standFootL;
                footR = standFootR;
                handsPlanted = progress >= 0.78f;
                feetPlanted = true;
                break;
            }

            case HandstandPhase.KickUp:
            {
                progress = Math.Clamp(input.PhaseTime / 0.58f, 0f, 1f);
                float s = Smoother01(progress);
                handL = leftFloor;
                handR = rightFloor;
                handsPlanted = true;
                feetPlanted = progress < 0.12f;

                float hipArc = MathF.Sin(s * MathF.PI) * 0.08f;
                hipPos = Vector3.Lerp(archHip, invHip, s) + new Vector3(0f, hipArc, 0f);
                hipPitch = float.Lerp(archPitch, invPitch, s);
                headPos = Vector3.Lerp(archHead, invHead, s);

                float lT = Smoother01((progress - 0.04f) / 0.78f);
                float rT = Smoother01((progress - 0.22f) / 0.78f);
                footL = KickArc(standFootL, invFootL, lT, sweepBack: -0.36f);
                footR = KickArc(standFootR, invFootR, rT, sweepBack: -0.28f);
                break;
            }

            case HandstandPhase.Balancing:
            {
                progress = 1f;
                handL = leftFloor;
                handR = rightFloor;
                handsPlanted = true;
                feetPlanted = false;

                float roll = Math.Clamp(input.BalanceTilt.X, -0.24f, 0.24f);
                float pitch = Math.Clamp(input.BalanceTilt.Y, -0.24f, 0.24f);
                float tiltMag = MathF.Sqrt(roll * roll + pitch * pitch);

                // Keep arms nearly straight & tall above the floor; subtle micro-flex only when actively catching a lean!
                float armFlex = MathF.Min(0.035f, tiltMag * 0.12f);
                hipPos = invHip + new Vector3(MathF.Sin(roll) * 0.32f, -armFlex, MathF.Sin(pitch) * 0.32f);
                hipPitch = invPitch + pitch * 0.80f;
                hipRoll = roll * 0.80f;
                headPos = invHead + new Vector3(MathF.Sin(roll) * 0.08f, -armFlex * 0.4f, MathF.Sin(pitch) * 0.08f);

                // Active gymnast leg scissor & lateral counter-balance!
                float scissorZ = Math.Clamp(pitch * 1.35f + input.BalanceTiltVel.Y * 0.16f, -0.36f, 0.36f);
                float counterX = -Math.Clamp(roll * 0.80f + input.BalanceTiltVel.X * 0.10f, -0.24f, 0.24f);
                float kneeSoft = MathF.Abs(scissorZ) * 0.12f;

                footL = invFootL + new Vector3(counterX + 0.02f, -armFlex - kneeSoft, -scissorZ);
                footR = invFootR + new Vector3(counterX - 0.02f, -armFlex - kneeSoft, scissorZ * 0.72f);
                break;
            }

            case HandstandPhase.Exit:
            {
                progress = Math.Clamp(input.PhaseTime / 0.42f, 0f, 1f);
                float legDownT = Smoother01(progress / 0.68f);
                float riseT = Smoother01((progress - 0.56f) / 0.44f);

                handL = Vector3.Lerp(leftFloor, standHandL, riseT);
                handR = Vector3.Lerp(rightFloor, standHandR, riseT);
                handsPlanted = progress < 0.62f;
                feetPlanted = progress >= 0.64f;

                float rDown = Smoother01(progress / 0.58f);
                float lDown = Smoother01((progress - 0.12f) / 0.58f);
                footR = KickArc(invFootR, standFootR, rDown, sweepBack: -0.28f);
                footL = KickArc(invFootL, standFootL, lDown, sweepBack: -0.32f);

                hipPos = Vector3.Lerp(Vector3.Lerp(invHip, archHip, legDownT), standHip, riseT);
                hipPitch = float.Lerp(float.Lerp(invPitch, archPitch, legDownT), 0f, riseT);
                headPos = Vector3.Lerp(Vector3.Lerp(invHead, archHead, legDownT), standHead, riseT);
                break;
            }
        }

        // Pitch-rotated anatomical poles so elbows & knees NEVER invert across 0 -> 180 deg!
        Quaternion bodyRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, hipPitch);
        Vector3 elbowBack = Vector3.Transform(-Vector3.UnitZ, bodyRot);
        Vector3 kneeFwd = Vector3.Transform(Vector3.UnitZ, bodyRot);

        Vector3 leftElbowPole = (handL + headPos) * 0.5f + elbowBack * 0.55f + Vector3.UnitX * 0.20f;
        Vector3 rightElbowPole = (handR + headPos) * 0.5f + elbowBack * 0.55f - Vector3.UnitX * 0.20f;
        Vector3 leftKneePole = (hipPos + footL) * 0.5f + kneeFwd * 0.55f + Vector3.UnitX * 0.06f;
        Vector3 rightKneePole = (hipPos + footR) * 0.5f + kneeFwd * 0.55f - Vector3.UnitX * 0.06f;

        return new ParametricHandstandSample
        {
            HipPos = hipPos,
            HipPitchRad = hipPitch,
            HipRollRad = hipRoll,
            HeadTarget = headPos,
            LeftHandTarget = handL,
            RightHandTarget = handR,
            LeftElbowPole = leftElbowPole,
            RightElbowPole = rightElbowPole,
            LeftFootTarget = footL,
            RightFootTarget = footR,
            LeftKneePole = leftKneePole,
            RightKneePole = rightKneePole,
            HandsPlanted = handsPlanted,
            FeetPlanted = feetPlanted,
            PhaseProgress = progress,
        };
    }

    private static Vector3 KickArc(Vector3 from, Vector3 to, float t, float sweepBack)
    {
        Vector3 linear = Vector3.Lerp(from, to, t);
        float arc = MathF.Sin(t * MathF.PI);
        return linear + new Vector3(0f, 0.16f * arc, sweepBack * arc);
    }
}
