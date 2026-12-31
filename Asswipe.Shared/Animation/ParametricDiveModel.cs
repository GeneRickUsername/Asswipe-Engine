using System.Numerics;

namespace Asswipe.Shared.Animation;

/// <summary>Inputs to the MGSV Dolphin Dive -> Forearm/Chest Impact Absorption -> Prone Slide model.</summary>
public struct ParametricDiveInput
{
    /// <summary>0..1 continuous progress through the dolphin dive.</summary>
    public float Phase;
    /// <summary>Horizontal launch speed (m/s).</summary>
    public float Speed;
    /// <summary>True when diving straight out of a crouch-sneak (slide_zoom F34-F37: launches low without popping upright!).</summary>
    public bool FromCrouch;
    public float RestFootY;
    public float RestHipX;
    public float RestHipY;
    public float ShoulderHalfWidth;
}

/// <summary>Whole-body MGSV Dolphin Dive pose sample (ends seamlessly in Front Crawl prone rest pose!).</summary>
public struct ParametricDiveSample
{
    public bool Active;
    public Vector3 HipPosChar;
    public float TrunkPitchRad;
    public float TrunkRollRad;
    public float SpinePitchRad;
    public float ChestPitchRad;
    public float NeckPitchRad;

    public Vector3 LeftElbowChar, RightElbowChar;
    public Vector3 LeftHandChar, RightHandChar;
    public Vector3 LeftArmPoleChar, RightArmPoleChar;
    public Vector3 LeftKneeChar, RightKneeChar;
    public Vector3 LeftFootChar, RightFootChar;
    public Vector3 LeftLegPoleChar, RightLegPoleChar;

    /// <summary>True during takeoff push-off (0..0.18): feet lock to floor driving the horizontal dive lunge.</summary>
    public bool FootPushOffLock;
    /// <summary>True during forearm/chest impact &amp; prone slide (0.48..1.0): elbows &amp; forearms absorb impact &amp; slide on floor.</summary>
    public bool ForearmsGrounded;
    public bool Airborne;
    public float ClearanceHeight;
}

/// <summary>
/// Purely procedural MGSV Dolphin Dive to Prone:
/// <list type="number">
/// <item><b>0.00..0.18 Push-Off</b>: feet locked to ground extending legs forcefully into a low horizontal launch.</item>
/// <item><b>0.18..0.48 Horizontal Flight</b>: Superman dive stretch (~72° forward pitch), arms extended ahead/wide protecting chest, legs trailing streamlined.</item>
/// <item><b>0.48..0.74 Impact Cushion</b>: elbows &amp; forearms plant ahead on floor absorbing downward energy while chin stays up looking forward.</item>
/// <item><b>0.74..1.00 Prone Slide -> Prone Rest</b>: slides cleanly on forearms &amp; knees into the exact Front Crawl prone rest pose (zero pop!).</item>
/// </list>
/// </summary>
public static class ParametricDiveModel
{
    private const float Deg = MathF.PI / 180f;

    private static float Smoother01(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    private static float Seg(float p, float a, float b) => Smoother01((p - a) / MathF.Max(1e-4f, b - a));

    public static ParametricDiveSample Evaluate(in ParametricDiveInput input)
    {
        float p = Math.Clamp(float.IsFinite(input.Phase) ? input.Phase : 0f, 0f, 1f);
        float footY = input.RestFootY > 0.02f ? input.RestFootY : 0.11f;
        float hipX = input.RestHipX > 0.03f ? input.RestHipX : 0.10f;
        float hipY = input.RestHipY > 0.45f ? input.RestHipY : 0.96f;
        float shW = input.ShoulderHalfWidth > 0.08f ? input.ShoulderHalfWidth : 0.185f;
        float speed01 = Math.Clamp((MathF.Max(2.5f, input.Speed) - 3.0f) / 4.5f, 0f, 1f);

        float tPush = Seg(p, 0.00f, 0.18f);
        float tFly = Seg(p, 0.18f, 0.48f);
        float tCatch = Seg(p, 0.48f, 0.74f);
        float tSlide = Seg(p, 0.74f, 1.00f);

        // Flat low horizontal rocket lunge (slide_zoom F3-F4: ~0.44 m flight height, NOT a high belly-flop!) -> dirt slide -> prone rest!
        float flyArc = 4f * tFly * (1f - tFly);
        float y0 = input.FromCrouch ? MathF.Max(0.46f, hipY * 0.52f) : hipY * 0.78f;
        float y1 = input.FromCrouch ? MathF.Max(0.42f, hipY * 0.48f) : hipY * 0.68f;
        float y3 = 0.19f;
        float y4 = 0.165f;
        float curY = p < 0.18f ? float.Lerp(y0, y1, tPush)
            : p < 0.48f ? float.Lerp(y1, 0.32f, tFly) + (0.06f + 0.04f * speed01) * flyArc
            : p < 0.74f ? float.Lerp(0.32f, y3, tCatch)
            : float.Lerp(y3, y4, tSlide);

        Vector3 hip = new(0f, curY, 0.12f * MathF.Sin(MathF.Min(1f, p / 0.55f) * MathF.PI));

        // Trunk pitches flat horizontal right off launch (~84° Superman flight F3-F4 -> ~85° straight-line dirt slide F5-F8)!
        float startPitch = input.FromCrouch ? 50f : 28f;
        float trunkPitch = Chain5(startPitch, 70f, 84f, 85f, 85f, tPush, tFly, tCatch, tSlide) * Deg;
        float spPitch = Chain5(10f, -2f, -6f, -3f, -2f, tPush, tFly, tCatch, tSlide) * Deg;
        float chPitch = Chain5(8f, -2f, -5f, -3f, -2f, tPush, tFly, tCatch, tSlide) * Deg;
        // Straight-line neck alignment matching MGSV low ladder crawl (-16° inline gaze, F45-F49)!
        float neckPitch = Chain5(-20f, -24f, -22f, -18f, -15f, tPush, tFly, tCatch, tSlide) * Deg;

        // Arms: reach STRAIGHT FORWARD ahead of the pitched shoulders (scaled by hipY/0.96 so 2.06 m skeletons extend
        // cleanly straight forward into Superman flight instead of hanging down!) -> forearm dirt catch -> slide -> tuck!
        float sLen = hipY / 0.96f;
        Vector3 lElbow = Chain5V(
            new(shW + 0.06f, y0 * 0.90f, 0.48f * sLen),
            new(shW + 0.05f, 0.48f, 0.86f * sLen),
            new(0.22f, 0.24f, 0.78f * sLen),
            new(0.20f, 0.068f, 0.48f * sLen),
            new(0.18f, 0.068f, 0.34f * sLen), tPush, tFly, tCatch, tSlide);
        Vector3 lHand = Chain5V(
            new(shW + 0.04f, y0 * 0.96f, 0.74f * sLen),
            new(shW + 0.04f, 0.44f, 1.14f * sLen),
            new(0.16f, 0.090f, 1.00f * sLen),
            new(0.14f, 0.055f, 0.70f * sLen),
            new(0.14f, 0.055f, 0.56f * sLen), tPush, tFly, tCatch, tSlide);

        Vector3 rElbow = new(-lElbow.X, lElbow.Y, lElbow.Z);
        Vector3 rHand = new(-lHand.X, lHand.Y, lHand.Z);

        // Legs: streamlined horizontal scissored Superman flight (slide_zoom F3-F4: stretched way back Z = -0.94 m at hip level!) -> flat dirt slide!
        float scissor = MathF.Sin(Math.Clamp((p - 0.14f) / 0.46f, 0f, 1f) * MathF.PI);
        Vector3 lKnee = Chain5V(
            new(hipX, 0.42f, -0.10f),
            new(hipX + 0.02f, 0.42f, -0.42f),
            new(0.16f, 0.40f, -0.52f),
            new(0.16f, 0.095f, -0.38f),
            new(0.15f, 0.078f, -0.35f), tPush, tFly, tCatch, tSlide) + new Vector3(0.02f, 0.08f, -0.04f) * scissor;
        Vector3 lFoot = Chain5V(
            new(hipX, footY, -0.22f),
            new(hipX + 0.02f, 0.42f, -0.78f),
            new(0.15f, 0.44f, -0.94f),
            new(0.14f, 0.080f, -0.76f),
            new(0.14f, 0.070f, -0.74f), tPush, tFly, tCatch, tSlide) + new Vector3(0.03f, 0.14f, -0.05f) * scissor;

        Vector3 rKnee = new(-lKnee.X, MathF.Max(0.078f, lKnee.Y - 0.12f * scissor), lKnee.Z + 0.08f * scissor);
        Vector3 rFoot = new(-lFoot.X, MathF.Max(0.070f, lFoot.Y - 0.22f * scissor), lFoot.Z + 0.12f * scissor);

        return new ParametricDiveSample
        {
            Active = true,
            HipPosChar = hip,
            TrunkPitchRad = trunkPitch,
            SpinePitchRad = spPitch,
            ChestPitchRad = chPitch,
            NeckPitchRad = neckPitch,
            LeftElbowChar = lElbow,
            RightElbowChar = rElbow,
            LeftHandChar = lHand,
            RightHandChar = rHand,
            LeftArmPoleChar = Vector3.Normalize(new(0.85f, 0.15f, -0.45f)),
            RightArmPoleChar = Vector3.Normalize(new(-0.85f, 0.15f, -0.45f)),
            LeftKneeChar = lKnee,
            RightKneeChar = rKnee,
            LeftFootChar = lFoot,
            RightFootChar = rFoot,
            LeftLegPoleChar = Vector3.Normalize(new(0.85f, 0.25f, 0.35f)),
            RightLegPoleChar = Vector3.Normalize(new(-0.85f, 0.25f, 0.35f)),
            FootPushOffLock = p < 0.18f,
            ForearmsGrounded = p >= 0.48f,
            Airborne = p >= 0.18f && p < 0.50f,
            ClearanceHeight = float.Lerp(1.25f, 0.45f, Smoother01(p / 0.65f)),
        };
    }

    private static float Chain5(float a, float b, float c, float d, float e, float t01, float t12, float t23, float t34) =>
        float.Lerp(float.Lerp(float.Lerp(float.Lerp(a, b, t01), c, t12), d, t23), e, t34);

    private static Vector3 Chain5V(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 e, float t01, float t12, float t23, float t34) =>
        Vector3.Lerp(Vector3.Lerp(Vector3.Lerp(Vector3.Lerp(a, b, t01), c, t12), d, t23), e, t34);
}
