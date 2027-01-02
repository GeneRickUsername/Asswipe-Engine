using System.Numerics;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components.Combat;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// Describes how an equipped hat, helmet, or hood compresses scalp hair above its rim while leaving
/// hair below the brim free to drape and swing naturally.
/// </summary>
public readonly record struct HairHatFit(
    float Coverage,
    float FullTuck,
    float RimFront,
    float RimSide,
    float RimBack)
{
    public static readonly HairHatFit None = new(0f, 0f, 0.25f, 0.25f, 0.25f);

    /// <summary>
    /// Derives exact hat/helmet compression geometry from any equipped Head/Hood garment
    /// (works automatically with Fedora, PASGT, Corinthian, Roman helmets, mail coifs, and future hat prototypes).
    /// </summary>
    public static HairHatFit FromHeadwear(in ClothingComponent? clothing, string socket)
    {
        if (clothing is { } c)
        {
            foreach (var (_, part) in c.WornSoft)
            {
                if (part.Kind == SoftKind.Coif)
                    return new HairHatFit(1f, 1f, -0.18f, -0.20f, -0.22f);

                if (part.Kind == SoftKind.Helmet && part.BandTop <= 0f)
                {
                    // SoftPart RimFront/Side/Back are measured relative to brow (~0.025 m above cranium center).
                    const float browOffset = 0.022f;
                    float rf = browOffset + part.RimFront;
                    float rs = browOffset + part.RimSide;
                    float rb = browOffset + part.RimBack;
                    bool enclosed = part.RimFront < -0.15f && part.RimSide < -0.10f;
                    return new HairHatFit(1f, enclosed ? 1f : 0f, rf, rs, rb);
                }
            }
        }

        // Generic hard helmet / hood fallback (e.g. SteelHelmet or future custom hat meshes)
        bool isHood = socket.Equals("Hood", StringComparison.OrdinalIgnoreCase);
        return isHood
            ? new HairHatFit(1f, 0.95f, -0.10f, -0.14f, -0.18f)
            : new HairHatFit(1f, 0.35f, 0.015f, -0.045f, -0.085f);
    }
}

/// <summary>
/// Lightweight 10-point spring-mass hair physics simulator (8 perimeter azimuth guides + 2 upper crown guides).
/// Driven by head linear acceleration, head rotational whip, gravity, and world wind; every hair card vertex
/// smoothly interpolates these 10 guide nodes on the GPU with zero per-frame mesh rebuilds.
/// </summary>
public sealed class HairPhysicsSim
{
    public const int GuideCount = 10;

    // 8 perimeter directions around the head (yaw = 0, 45, ..., 315 deg) + 2 upper crown guides (left/right)
    private static readonly Vector3[] RestDirs =
    [
        Vector3.Normalize(new( 0.000f, -0.18f,  1.000f)), // 0: Front
        Vector3.Normalize(new( 0.707f, -0.18f,  0.707f)), // 1: Front-Left
        Vector3.Normalize(new( 1.000f, -0.22f,  0.000f)), // 2: Left
        Vector3.Normalize(new( 0.707f, -0.22f, -0.707f)), // 3: Back-Left
        Vector3.Normalize(new( 0.000f, -0.24f, -1.000f)), // 4: Back
        Vector3.Normalize(new(-0.707f, -0.22f, -0.707f)), // 5: Back-Right
        Vector3.Normalize(new(-1.000f, -0.22f,  0.000f)), // 6: Right
        Vector3.Normalize(new(-0.707f, -0.18f,  0.707f)), // 7: Front-Right
        Vector3.Normalize(new( 0.420f,  0.880f,  0.220f)), // 8: Left Crown
        Vector3.Normalize(new(-0.420f,  0.880f,  0.220f)), // 9: Right Crown
    ];

    private readonly Vector3[] _disp = new Vector3[GuideCount];
    private readonly Vector3[] _vel = new Vector3[GuideCount];

    private bool _initialized;
    private Vector3 _prevHeadPos;
    private Vector3 _prevHeadVel;
    private Quaternion _prevHeadRot = Quaternion.Identity;
    private float _time;

    // Smoothly interpolated hat adaptation state so donning/doffing hats never pops
    private float _hatCompress;
    private float _fullTuck;
    private float _rimFront = 0.25f;
    private float _rimSide = 0.25f;
    private float _rimBack = 0.25f;

    public ReadOnlySpan<Vector3> Displacements => _disp;
    public float HatCompress => _hatCompress;
    public float FullTuck => _fullTuck;

    public void Reset(Vector3 headPos, Quaternion headRot, in HairHatFit hat)
    {
        _initialized = true;
        _prevHeadPos = headPos;
        _prevHeadVel = Vector3.Zero;
        _prevHeadRot = headRot;
        Array.Clear(_disp);
        Array.Clear(_vel);
        _hatCompress = hat.Coverage;
        _fullTuck = hat.FullTuck;
        _rimFront = hat.RimFront;
        _rimSide = hat.RimSide;
        _rimBack = hat.RimBack;
    }

    public void Step(float dt, Vector3 headWorldPos, Quaternion headWorldRot, Vector3 windWorld, float hairLength, in HairHatFit targetHat)
    {
        if (dt <= 1e-5f) return;
        dt = MathF.Min(dt, 0.05f);
        headWorldRot = headWorldRot.LengthSquared() > 1e-6f ? Quaternion.Normalize(headWorldRot) : Quaternion.Identity;

        if (!_initialized || Vector3.DistanceSquared(headWorldPos, _prevHeadPos) > 9.0f)
        {
            Reset(headWorldPos, headWorldRot, targetHat);
            return;
        }

        _time = (_time + dt) % 1000f;

        // 1. Smooth hat/helmet adaptation transition
        float hatLerp = 1f - MathF.Exp(-dt * 14f);
        _hatCompress = float.Lerp(_hatCompress, targetHat.Coverage, hatLerp);
        _fullTuck = float.Lerp(_fullTuck, targetHat.FullTuck, hatLerp);
        if (targetHat.Coverage > 0.01f)
        {
            _rimFront = float.Lerp(_rimFront, targetHat.RimFront, hatLerp);
            _rimSide = float.Lerp(_rimSide, targetHat.RimSide, hatLerp);
            _rimBack = float.Lerp(_rimBack, targetHat.RimBack, hatLerp);
        }

        // 2. Measure head linear velocity, linear acceleration, and angular velocity
        Vector3 headVel = (headWorldPos - _prevHeadPos) / dt;
        Vector3 headAcc = (headVel - _prevHeadVel) / dt;
        float accMag = headAcc.Length();
        if (accMag > 28f) headAcc *= 28f / accMag;

        Quaternion dq = headWorldRot * Quaternion.Inverse(_prevHeadRot);
        if (dq.W < 0f) dq = -dq;
        float sinHalf = MathF.Sqrt(dq.X * dq.X + dq.Y * dq.Y + dq.Z * dq.Z);
        Vector3 angVel = Vector3.Zero;
        if (sinHalf > 1e-5f)
        {
            float angle = 2f * MathF.Atan2(sinHalf, Math.Clamp(dq.W, -1f, 1f));
            angVel = new Vector3(dq.X, dq.Y, dq.Z) * (angle / (sinHalf * dt));
            float wMag = angVel.Length();
            if (wMag > 16f) angVel *= 16f / wMag;
        }

        _prevHeadPos = headWorldPos;
        _prevHeadVel = Vector3.Lerp(_prevHeadVel, headVel, 0.5f);
        _prevHeadRot = headWorldRot;

        // 3. Tune spring stiffness & travel amplitude to hair length (longer hair swings wider and slower)
        float len = Math.Clamp(hairLength, 0.05f, 0.55f);
        float maxSway = MathF.Min(0.16f, len * 0.44f);
        float stiffness = float.Lerp(62f, 30f, Math.Clamp((len - 0.08f) / 0.30f, 0f, 1f));
        float damping = float.Lerp(8.8f, 5.6f, Math.Clamp((len - 0.08f) / 0.30f, 0f, 1f));
        float leverArm = 0.08f + len * 0.42f;

        // Velocity drag makes hair stream smoothly backward while sprinting or falling!
        Vector3 airDrag = -headVel * MathF.Min(0.18f, 0.07f + len * 0.25f);
        float dragMag = airDrag.Length();
        if (dragMag > 1.8f) airDrag *= 1.8f / dragMag;

        for (int k = 0; k < GuideCount; k++)
        {
            bool isCrown = k >= 8;
            Vector3 dWorld = Vector3.Transform(RestDirs[k], headWorldRot);

            // Inertial reaction to head acceleration + rotational whip around head pivot + air drag + gusting wind
            Vector3 inertia = -headAcc * (isCrown ? 0.32f : 0.62f);
            Vector3 rotWhip = -Vector3.Cross(angVel, dWorld * leverArm) * (isCrown ? 0.35f : 0.85f);
            float gust = 0.85f + 0.35f * MathF.Sin(_time * 2.9f + k * 0.83f);
            Vector3 windForce = windWorld * ((isCrown ? 0.10f : 0.22f) * gust) + airDrag;

            // Under-hat damping pins crown guides tight while letting lower hanging guides swing under the brim
            float mobility = isCrown ? (1f - _hatCompress * 0.92f) : (1f - _fullTuck * 0.88f);
            Vector3 extForce = (inertia + rotWhip + windForce) * mobility;

            // Spring-mass update (semi-implicit Euler)
            Vector3 accel = extForce - _disp[k] * stiffness - _vel[k] * damping;
            _vel[k] += accel * dt;
            _disp[k] += _vel[k] * dt;

            // Head/shoulder outward collision constraint: never allow guides to penetrate inward into the skull/face
            float inward = Vector3.Dot(_disp[k], dWorld);
            if (inward < -0.010f)
            {
                _disp[k] -= dWorld * (inward + 0.010f);
                float vn = Vector3.Dot(_vel[k], dWorld);
                if (vn < 0f) _vel[k] -= dWorld * vn;
            }

            // Clamp maximum displacement radius for unconditional stability
            float cap = maxSway * (isCrown ? 0.45f : 1.0f) * MathF.Max(0.10f, mobility);
            float dLen = _disp[k].Length();
            if (dLen > cap && dLen > 1e-6f)
            {
                _disp[k] *= cap / dLen;
                _vel[k] *= 0.72f;
            }
        }
    }

    /// <summary>
    /// Packs the 10 world-space guide displacements + cranium frame + hat rim parameters into 3 Matrix4x4 slots
    /// stored right in GlobalBoneSsbo (zero extra descriptor sets or buffers!).
    /// C# row i = GLSL mat4 column i.
    /// </summary>
    public void PackGpuMatrices(Vector3 craniumCenter, Vector3 craniumRadii, out Matrix4x4 m0, out Matrix4x4 m1, out Matrix4x4 m2)
    {
        m0 = new Matrix4x4(
            _disp[0].X, _disp[0].Y, _disp[0].Z, 0f,
            _disp[1].X, _disp[1].Y, _disp[1].Z, 0f,
            _disp[2].X, _disp[2].Y, _disp[2].Z, 0f,
            _disp[3].X, _disp[3].Y, _disp[3].Z, 0f);

        m1 = new Matrix4x4(
            _disp[4].X, _disp[4].Y, _disp[4].Z, 0f,
            _disp[5].X, _disp[5].Y, _disp[5].Z, 0f,
            _disp[6].X, _disp[6].Y, _disp[6].Z, 0f,
            _disp[7].X, _disp[7].Y, _disp[7].Z, 0f);

        m2 = new Matrix4x4(
            _disp[8].X, _disp[8].Y, _disp[8].Z, _hatCompress,
            _disp[9].X, _disp[9].Y, _disp[9].Z, _fullTuck,
            craniumCenter.X, craniumCenter.Y, craniumCenter.Z, craniumRadii.Y,
            _rimFront, _rimSide, _rimBack, craniumRadii.X);
    }
}
