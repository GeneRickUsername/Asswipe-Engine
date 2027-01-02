using System.Numerics;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Analytical body capsule used to keep simulated cloth hems &amp; capes from clipping into the torso or thighs.</summary>
public readonly record struct ClothCapsule(Vector3 A, Vector3 B, float Radius);

/// <summary>
/// Selective coarse-proxy XPBD (Extended Position-Based Dynamics) cloth simulator for long free-hanging garments
/// (capes, cloaks, trench coat tails, robes, and free-hanging flaps). Tight shirts, pants, vests, belts, and helmets
/// bypass this completely (zero CPU cost) and remain pure bone-skinned + vertex wind.
/// <para>
/// Simulates a 4×4 proxy cloth grid (Row 0 pinned to live shoulders/waist, Rows 1–3 solved with sub-stepped XPBD
/// distance + bend constraints, velocity drag, live wind, and torso/thigh capsule collision) and packs the 12 moving
/// world-space node displacements into 4 Matrix4x4 slots inside GlobalBoneSsbo for bilinear GPU interpolation.
/// </para>
/// </summary>
public sealed class ClothProxySim
{
    public const int Cols = 4;
    public const int Rows = 4;

    private readonly Vector3[,] _localRest = new Vector3[Cols, Rows];
    private readonly Vector3[,] _pos = new Vector3[Cols, Rows];
    private readonly Vector3[,] _prevPos = new Vector3[Cols, Rows];
    private readonly Vector3[,] _vel = new Vector3[Cols, Rows];
    private readonly Vector3[,] _disp = new Vector3[Cols, Rows];
    private readonly float[,] _restV = new float[Cols, Rows];
    private readonly float[,] _restH = new float[Cols, Rows];
    private readonly float[,] _restBend = new float[Cols, Rows];

    private readonly bool _cyclic;
    private readonly float _centerX;
    private readonly float _centerZ;
    private readonly float _topY;
    private readonly float _bottomY;
    private readonly float _halfWidthX;
    private readonly float _stiffness;
    private readonly bool _heavyMail;

    private bool _initialized;
    private Vector3 _prevRootPos;
    private float _time;

    public bool IsCyclic => _cyclic;
    public float TopY => _topY;
    public float BottomY => _bottomY;

    /// <summary>True ONLY for soft parts with long free-hanging fabric that benefit from dynamic XPBD motion.</summary>
    public static bool NeedsDynamics(SoftPart part) => part.Stiff < 0.92f && part.Kind switch
    {
        SoftKind.Cape => true,
        SoftKind.Shirt => part.Tail >= 0.24f, // Trench coats, hauberks, long robes (skips regular T-shirts & vests!)
        SoftKind.Panel => part.Flap >= 0.25f, // Free-hanging storm flaps & back yokes
        _ => false
    };

    public ClothProxySim(SoftPart part, MeshData mesh, ClothBody body)
    {
        _cyclic = part.Kind == SoftKind.Shirt;
        _stiffness = Math.Clamp(part.Stiff, 0f, 1f);
        _heavyMail = part.Surface == Asswipe.Shared.Components.Graphics.SurfaceMaterial.Mail;

        // Measure bind-pose bounds of the free-hanging portion of the mesh
        Vector3 minP = new(float.MaxValue), maxP = new(float.MinValue);
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            var p = mesh.Vertices[i].Position;
            minP = Vector3.Min(minP, p);
            maxP = Vector3.Max(maxP, p);
        }
        if (mesh.Vertices.Length == 0)
        {
            minP = new(-0.25f, body.Ankle, -0.25f);
            maxP = new(0.25f, body.NeckBase, 0.25f);
        }

        _centerX = body.Middle.X;
        _centerZ = body.Middle.Z;
        // For trench coats / shirts, start the proxy grid at the waist (upper torso stays tightly skinned!).
        // For capes, start at the shoulder crest (NeckBase - 0.10 m).
        _topY = part.Kind == SoftKind.Shirt
            ? MathF.Min(maxP.Y, body.Waist + 0.04f)
            : part.Kind == SoftKind.Cape
                ? MathF.Min(maxP.Y, body.NeckBase - 0.06f)
                : maxP.Y;
        _bottomY = MathF.Min(_topY - 0.12f, minP.Y);
        _halfWidthX = MathF.Max(0.14f, MathF.Max(MathF.Abs(maxP.X - _centerX), MathF.Abs(minP.X - _centerX)));

        float avgBackZ = part.Kind == SoftKind.Cape ? minP.Z : _centerZ;
        float avgRadiusXZ = MathF.Max(0.14f, ((maxP.X - minP.X) + (maxP.Z - minP.Z)) * 0.25f);

        for (int r = 0; r < Rows; r++)
        {
            float vr = r / (float)(Rows - 1);
            float y = float.Lerp(_topY, _bottomY, vr);
            for (int c = 0; c < Cols; c++)
            {
                if (_cyclic)
                {
                    // 4 cardinal azimuths around the skirt: 0=+Z front, 1=+X left, 2=-Z back, 3=-X right
                    float angle = c * (MathF.PI * 0.5f);
                    float rad = avgRadiusXZ * (1f + 0.22f * vr);
                    _localRest[c, r] = new Vector3(_centerX + MathF.Sin(angle) * rad, y, _centerZ + MathF.Cos(angle) * rad);
                }
                else
                {
                    // Spanning left-to-right across the cape / panel width
                    float u = c / (float)(Cols - 1) * 2f - 1f;
                    float x = _centerX + u * _halfWidthX * (0.72f + 0.28f * vr);
                    float z = part.Kind == SoftKind.Cape
                        ? float.Lerp(_centerZ - 0.12f, avgBackZ - 0.04f, vr) + MathF.Abs(u) * 0.05f
                        : float.Lerp(minP.Z, maxP.Z, 0.5f);
                    _localRest[c, r] = new Vector3(x, y, z);
                }
            }
        }

        // Precompute exact rest edge lengths for XPBD structural & bend constraints
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++)
            {
                if (r > 0) _restV[c, r] = MathF.Max(0.03f, Vector3.Distance(_localRest[c, r - 1], _localRest[c, r]));
                if (r > 1) _restBend[c, r] = MathF.Max(0.05f, Vector3.Distance(_localRest[c, r - 2], _localRest[c, r]));
                if (c + 1 < Cols || _cyclic)
                {
                    int nc = (c + 1) % Cols;
                    _restH[c, r] = MathF.Max(0.03f, Vector3.Distance(_localRest[c, r], _localRest[nc, r]));
                }
            }
        }
    }

    public Vector3 GetDisplacement(int col, int row) => _disp[col, row];

    public void Reset(Matrix4x4 bodyWorld)
    {
        _initialized = true;
        _prevRootPos = bodyWorld.Translation;
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++)
            {
                var p = Vector3.Transform(_localRest[c, r], bodyWorld);
                _pos[c, r] = p;
                _prevPos[c, r] = p;
                _vel[c, r] = Vector3.Zero;
                _disp[c, r] = Vector3.Zero;
            }
        }
    }

    /// <summary>
    /// Advances the 4×4 XPBD cloth proxy grid by <paramref name="dt"/> seconds against world motion, gravity,
    /// live wind, and analytical torso/thigh capsules.
    /// </summary>
    public void Step(float dt, Matrix4x4 bodyWorld, Vector3 gravityWorld, Vector3 windWorld, ReadOnlySpan<ClothCapsule> capsules)
    {
        if (dt <= 1e-5f) return;
        dt = MathF.Min(dt, 0.04f);

        Vector3 rootPos = bodyWorld.Translation;
        if (!_initialized || Vector3.DistanceSquared(rootPos, _prevRootPos) > 9.0f)
        {
            Reset(bodyWorld);
            return;
        }

        _time = (_time + dt) % 1000f;
        Vector3 bodyVel = (rootPos - _prevRootPos) / dt;
        float speed = bodyVel.Length();
        if (speed > 18f) bodyVel *= 18f / speed;
        _prevRootPos = rootPos;

        // Compute current skinned world target positions for all 16 nodes
        Span<Vector3> restWorld = stackalloc Vector3[Cols * Rows];
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Cols; c++)
                restWorld[r * Cols + c] = Vector3.Transform(_localRest[c, r], bodyWorld);

        const int Substeps = 2;
        const int Iterations = 3;
        float sdt = dt / Substeps;
        float invSdt = 1f / sdt;

        // XPBD compliance tuned by fabric weight (stiff/mail resists bending & stretch; light wool flows freely!)
        float stretchCompliance = _heavyMail ? 0.0001f : 0.0004f;
        float bendCompliance = float.Lerp(0.018f, 0.0008f, _heavyMail ? 0.9f : _stiffness);
        float alphaStretch = stretchCompliance / (sdt * sdt);
        float alphaBend = bendCompliance / (sdt * sdt);
        float dampFactor = _heavyMail ? MathF.Exp(-sdt * 7.0f) : MathF.Exp(-sdt * 4.2f);
        float windScale = _heavyMail ? 0.35f : (1.0f - _stiffness * 0.65f);
        float dragCoeff = _heavyMail ? 0.45f : 1.15f;
        float tetherPull = float.Lerp(10f, 34f, _heavyMail ? 0.75f : _stiffness);

        for (int sub = 0; sub < Substeps; sub++)
        {
            // 1. Pin row 0 to live shoulders/waist; integrate rows 1..3 with gravity, air drag, wind gusts, and gentle rest-shape tether
            for (int c = 0; c < Cols; c++)
            {
                _pos[c, 0] = restWorld[c];
                _prevPos[c, 0] = restWorld[c];
                _vel[c, 0] = bodyVel;
            }

            for (int r = 1; r < Rows; r++)
            {
                float rowW = r / (float)(Rows - 1); // 0.33, 0.67, 1.0
                for (int c = 0; c < Cols; c++)
                {
                    _prevPos[c, r] = _pos[c, r];
                    Vector3 relAir = windWorld - _vel[c, r];
                    float gust = 0.78f + 0.32f * MathF.Sin(_time * 3.4f + c * 1.35f + r * 0.9f);
                    Vector3 windAccel = relAir * (dragCoeff * gust * windScale * (0.45f + 0.55f * rowW));
                    // Gentle elastic memory back toward skinned rest silhouette prevents capes from collapsing flat in zero-G/calm air
                    Vector3 tetherAccel = (restWorld[r * Cols + c] - _pos[c, r]) * (tetherPull * (1.25f - 0.55f * rowW));
                    Vector3 accel = gravityWorld * (_heavyMail ? 0.95f : 0.42f) + windAccel + tetherAccel;

                    _vel[c, r] = (_vel[c, r] + accel * sdt) * dampFactor;
                    _pos[c, r] += _vel[c, r] * sdt;
                }
            }

            // 2. XPBD Distance + Bend Constraint Solver
            for (int iter = 0; iter < Iterations; iter++)
            {
                // Vertical structural distance constraints (top-down Gauss-Seidel -> zero rubbery stretch!)
                for (int r = 1; r < Rows; r++)
                {
                    float w0 = r == 1 ? 0f : 1f;
                    const float w1 = 1f;
                    for (int c = 0; c < Cols; c++)
                        SolveDistance(ref _pos[c, r - 1], ref _pos[c, r], _restV[c, r], w0, w1, alphaStretch);
                }

                // Horizontal structural constraints (keeps cape/skirt width intact!)
                for (int r = 1; r < Rows; r++)
                {
                    int hCount = _cyclic ? Cols : Cols - 1;
                    for (int c = 0; c < hCount; c++)
                    {
                        int nc = (c + 1) % Cols;
                        SolveDistance(ref _pos[c, r], ref _pos[nc, r], _restH[c, r], 1f, 1f, alphaStretch * 2f);
                    }
                }

                // Vertical bending constraints (smooth drapery curvature)
                for (int r = 2; r < Rows; r++)
                {
                    float w0 = r == 2 ? 0f : 1f;
                    for (int c = 0; c < Cols; c++)
                        SolveDistance(ref _pos[c, r - 2], ref _pos[c, r], _restBend[c, r], w0, 1f, alphaBend);
                }

                // 3. Analytical Body Capsule Collisions (torso/pelvis + left/right thighs!)
                for (int r = 1; r < Rows; r++)
                {
                    for (int c = 0; c < Cols; c++)
                    {
                        for (int k = 0; k < capsules.Length; k++)
                            PushOutOfCapsule(ref _pos[c, r], capsules[k]);
                    }
                }
            }

            // 4. Derive velocities from constrained positions & clamp maximum travel from skinned rest pose
            for (int r = 1; r < Rows; r++)
            {
                float maxTravel = 0.16f + 0.30f * (r / (float)(Rows - 1));
                for (int c = 0; c < Cols; c++)
                {
                    Vector3 rest = restWorld[r * Cols + c];
                    Vector3 d = _pos[c, r] - rest;
                    float dLen = d.Length();
                    if (dLen > maxTravel && dLen > 1e-6f)
                        _pos[c, r] = rest + d * (maxTravel / dLen);

                    _vel[c, r] = (_pos[c, r] - _prevPos[c, r]) * invSdt;
                }
            }
        }

        // Store world-space displacements relative to skinned rest pose for GPU interpolation
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Cols; c++)
                _disp[c, r] = r == 0 ? Vector3.Zero : (_pos[c, r] - restWorld[r * Cols + c]);
    }

    private static void SolveDistance(ref Vector3 p0, ref Vector3 p1, float restLen, float w0, float w1, float alpha)
    {
        Vector3 delta = p1 - p0;
        float len = delta.Length();
        if (len < 1e-6f) return;
        float wSum = w0 + w1;
        if (wSum < 1e-6f) return;
        float c = len - restLen;
        float lambda = -c / (wSum + alpha);
        Vector3 corr = delta * (lambda / len);
        if (w0 > 0f) p0 -= corr * w0;
        if (w1 > 0f) p1 += corr * w1;
    }

    private static void PushOutOfCapsule(ref Vector3 p, in ClothCapsule cap)
    {
        Vector3 ab = cap.B - cap.A;
        float abLenSq = ab.LengthSquared();
        float t = abLenSq > 1e-6f ? Math.Clamp(Vector3.Dot(p - cap.A, ab) / abLenSq, 0f, 1f) : 0f;
        Vector3 closest = cap.A + ab * t;
        Vector3 d = p - closest;
        float distSq = d.LengthSquared();
        float minR = cap.Radius;
        if (distSq >= minR * minR) return;
        Vector3 n = distSq > 1e-8f ? d / MathF.Sqrt(distSq) : -Vector3.UnitZ;
        p = closest + n * minR;
    }

    /// <summary>
    /// Packs the 12 moving proxy displacements (rows 1..3 × 4 cols) + bind-pose mapping header into 4 Matrix4x4s
    /// for zero-copy GPU lookup inside GlobalBoneSsbo.
    /// </summary>
    public void PackGpuMatrices(out Matrix4x4 m0, out Matrix4x4 m1, out Matrix4x4 m2, out Matrix4x4 m3)
    {
        m0 = new Matrix4x4(
            _disp[0, 1].X, _disp[0, 1].Y, _disp[0, 1].Z, 0f,
            _disp[1, 1].X, _disp[1, 1].Y, _disp[1, 1].Z, 0f,
            _disp[2, 1].X, _disp[2, 1].Y, _disp[2, 1].Z, 0f,
            _disp[3, 1].X, _disp[3, 1].Y, _disp[3, 1].Z, 0f);

        m1 = new Matrix4x4(
            _disp[0, 2].X, _disp[0, 2].Y, _disp[0, 2].Z, 0f,
            _disp[1, 2].X, _disp[1, 2].Y, _disp[1, 2].Z, 0f,
            _disp[2, 2].X, _disp[2, 2].Y, _disp[2, 2].Z, 0f,
            _disp[3, 2].X, _disp[3, 2].Y, _disp[3, 2].Z, 0f);

        m2 = new Matrix4x4(
            _disp[0, 3].X, _disp[0, 3].Y, _disp[0, 3].Z, 0f,
            _disp[1, 3].X, _disp[1, 3].Y, _disp[1, 3].Z, 0f,
            _disp[2, 3].X, _disp[2, 3].Y, _disp[2, 3].Z, 0f,
            _disp[3, 3].X, _disp[3, 3].Y, _disp[3, 3].Z, 0f);

        m3 = new Matrix4x4(
            _centerX, _topY, _bottomY, _cyclic ? 1f : 0f,
            _halfWidthX, _centerZ, 1f, 0f,
            0f, 0f, 0f, 0f,
            0f, 0f, 0f, 0f);
    }
}
