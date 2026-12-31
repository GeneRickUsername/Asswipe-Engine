using System.Numerics;
using Asswipe.Shared.Data.Cars;

namespace Asswipe.Shared.Craft;

public enum TrackSuspensionKind : byte
{
    TorsionBar = 0,
    VVSSBogie = 1,
    HVSSBogie = 2,
    Interleaved = 3,
    Rigid = 4
}

/// <summary>
/// Sprocket-style adjustable procedural tank track assembly built directly on <see cref="TrackSplineLoop"/>
/// (completely unchained from voxel <c>BlockGrid</c> cells). Adjust length, track width, road wheel count/radius,
/// return rollers, bogie/interleaved suspension layout, and shoe pitch live — generating articulated track shoes,
/// road wheels, drive sprocket, idler, metric UV2, and oriented physics colliders.
/// </summary>
public sealed class ProceduralTrackAssembly
{
    public float Length { get; set; } = 3.8f;
    public float TrackWidth { get; set; } = 0.46f;
    public int RoadWheelCount { get; set; } = 6;
    public float RoadWheelRadius { get; set; } = 0.28f;
    public int ReturnRollerCount { get; set; } = 3;
    public float SprocketLift { get; set; } = 0.32f;
    public float SprocketOutset { get; set; } = 0.42f;
    public float SuspensionTravel { get; set; } = 0.24f;
    public TrackSuspensionKind SuspensionKind { get; set; } = TrackSuspensionKind.VVSSBogie;
    public float ShoePitch { get; set; } = 0.16f;
    public float ShoeThickness { get; set; } = 0.045f;
    public float TreadScrollOffset { get; set; } = 0f;
    public float[] RoadWheelDrops { get; set; } = Array.Empty<float>();
    public int Revision { get; set; } = 1;

    public TrackSplineLoop Spline { get; } = new();

    public void MarkDirty() => Revision++;

    public void EnsureDropsArray()
    {
        int n = Math.Clamp(RoadWheelCount, 2, 12);
        if (RoadWheelDrops.Length != n)
        {
            RoadWheelDrops = new float[n];
            for (int i = 0; i < n; i++) RoadWheelDrops[i] = SuspensionTravel * 0.45f;
        }
    }

    public void RebuildSpline()
    {
        EnsureDropsArray();
        int n = RoadWheelDrops.Length;
        Span<float> wheelZ = stackalloc float[n];
        float halfSpan = MathF.Max(0.4f, Length * 0.5f - SprocketOutset);
        for (int i = 0; i < n; i++)
        {
            float t = n == 1 ? 0.5f : (float)i / (n - 1);
            wheelZ[i] = float.Lerp(-halfSpan, halfSpan, t);
            // VVSS Sherman bogie grouping: pairs sit closer together in 3 twin bogies!
            if (SuspensionKind == TrackSuspensionKind.VVSSBogie && n >= 4)
            {
                int pair = i / 2;
                int pairs = Math.Max(1, (n + 1) / 2);
                float pairCenter = pairs == 1 ? 0f : float.Lerp(-halfSpan * 0.86f, halfSpan * 0.86f, (float)pair / (pairs - 1));
                float pairOff = (i % 2 == 0 ? -1f : 1f) * MathF.Min(RoadWheelRadius * 1.12f, halfSpan / pairs * 0.52f);
                wheelZ[i] = pairCenter + pairOff;
            }
        }
        Spline.Rebuild(wheelZ, RoadWheelDrops, RoadWheelRadius, SprocketLift, SprocketOutset);
    }

    public float ComputeMassKg()
    {
        float beltArea = Spline.TotalLength * TrackWidth;
        float beltMass = beltArea * ShoeThickness * 7850f * 0.55f;
        float wheelMass = Math.Clamp(RoadWheelCount, 2, 12) * (MathF.PI * RoadWheelRadius * RoadWheelRadius * TrackWidth * 0.35f * 7850f);
        return MathF.Max(80f, beltMass + wheelMass + 95f);
    }

    /// <summary>Tessellates articulated track shoes, road wheels, sprockets, return rollers, and colliders with uniform metric UV2.</summary>
    public CraftMeshData BuildMesh(int totalMaterialSlots = 6)
    {
        RebuildSpline();
        var data = new CraftMeshData();
        int slots = Math.Max(1, totalMaterialSlots);
        Vector2 shoeUv1 = new((5 + 0.5f) / slots, 0.5f); // DarkIron slot
        Vector2 wheelUv1 = new((0 + 0.5f) / slots, 0.5f); // RHA/Steel slot
        Vector4 shoeCol = new(0.88f, 0.88f, 0.90f, 1f);
        Vector4 wheelCol = Vector4.One;

        float halfW = TrackWidth * 0.5f;
        float pitch = Math.Clamp(ShoePitch, 0.08f, 0.35f);
        int shoeCount = Math.Clamp((int)MathF.Round(Spline.TotalLength / pitch), 12, 140);
        float actualPitch = Spline.TotalLength / shoeCount;

        // 1. Articulated track shoes following the spline loop
        for (int i = 0; i < shoeCount; i++)
        {
            float s = i * actualPitch + TreadScrollOffset;
            Vector2 p2 = Spline.Sample(s, out Vector2 n2);
            Vector2 t2 = new(-n2.Y, n2.X); // tangent along track run (Z-Y plane)
            Vector3 center = new(0f, p2.Y, p2.X);
            Vector3 up = new(0f, n2.Y, n2.X);
            Vector3 fwd = new(0f, t2.Y, t2.X);
            AddOrientedBox(data, center, Vector3.UnitX, up, fwd,
                new Vector3(TrackWidth, ShoeThickness, actualPitch * 0.90f),
                shoeCol, shoeUv1, s, TrackWidth);
        }

        // 2. Road wheels (with interleaved lateral stagger when SuspensionKind == Interleaved)
        int n = RoadWheelDrops.Length;
        float halfSpan = MathF.Max(0.4f, Length * 0.5f - SprocketOutset);
        for (int i = 0; i < n; i++)
        {
            float t = n == 1 ? 0.5f : (float)i / (n - 1);
            float z = float.Lerp(-halfSpan, halfSpan, t);
            if (SuspensionKind == TrackSuspensionKind.VVSSBogie && n >= 4)
            {
                int pair = i / 2;
                int pairs = Math.Max(1, (n + 1) / 2);
                float pairCenter = pairs == 1 ? 0f : float.Lerp(-halfSpan * 0.86f, halfSpan * 0.86f, (float)pair / (pairs - 1));
                float pairOff = (i % 2 == 0 ? -1f : 1f) * MathF.Min(RoadWheelRadius * 1.12f, halfSpan / pairs * 0.52f);
                z = pairCenter + pairOff;
            }
            float xOff = SuspensionKind == TrackSuspensionKind.Interleaved ? ((i % 2 == 0 ? -1f : 1f) * TrackWidth * 0.16f) : 0f;
            float wThick = SuspensionKind == TrackSuspensionKind.Interleaved ? TrackWidth * 0.45f : TrackWidth * 0.72f;
            AddCylinderX(data, new Vector3(xOff, -RoadWheelDrops[i], z), RoadWheelRadius * 0.96f, wThick, 12, wheelCol, wheelUv1);
        }

        // 3. Raised rear drive sprocket & raised front idler
        float sprR = RoadWheelRadius * 0.84f;
        AddCylinderX(data, new Vector3(0f, Spline.RearSprocket.Y, Spline.RearSprocket.X), sprR, TrackWidth * 0.80f, 12, shoeCol, shoeUv1);
        AddCylinderX(data, new Vector3(0f, Spline.FrontIdler.Y, Spline.FrontIdler.X), sprR, TrackWidth * 0.76f, 12, wheelCol, wheelUv1);

        // 4. Upper return rollers
        int rollers = Math.Clamp(ReturnRollerCount, 0, 6);
        for (int r = 0; r < rollers; r++)
        {
            float frac = (r + 1f) / (rollers + 1f);
            float rz = float.Lerp(Spline.RearSprocket.X, Spline.FrontIdler.X, frac);
            float ry = MathF.Max(Spline.RearSprocket.Y, Spline.FrontIdler.Y) + sprR * 0.42f;
            AddCylinderX(data, new Vector3(0f, ry, rz), RoadWheelRadius * 0.36f, TrackWidth * 0.65f, 8, shoeCol, shoeUv1);
        }

        // 5. Compact bounding slab collider representing the armored track run
        float minY = -RoadWheelDrops.Max() - RoadWheelRadius - ShoeThickness;
        float maxY = MathF.Max(Spline.RearSprocket.Y, Spline.FrontIdler.Y) + sprR + ShoeThickness;
        float minZ = Spline.RearSprocket.X - sprR;
        float maxZ = Spline.FrontIdler.X + sprR;
        data.Colliders.Add(new CraftColliderSlab(
            new Vector3(0f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f),
            Quaternion.Identity,
            new Vector3(TrackWidth, MathF.Max(0.25f, maxY - minY), MathF.Max(0.6f, maxZ - minZ)),
            -1,
            HullSectorKind.Solid));

        return data;
    }

    internal static CraftMeshVertex MakeVert(Vector3 pos, Vector3 n, Vector2 uv0, Vector4 col, Vector2 uv1, Vector2 uv2) =>
        new() { Position = pos, Normal = n, UV0 = uv0, Color = col, UV1 = uv1, UV2 = uv2 };

    internal static void AddOrientedBox(CraftMeshData data, Vector3 center, Vector3 right, Vector3 up, Vector3 fwd,
        Vector3 size, Vector4 col, Vector2 uv1, float uvAlong, float uvAcross)
    {
        Vector3 hx = right * (size.X * 0.5f);
        Vector3 hy = up * (size.Y * 0.5f);
        Vector3 hz = fwd * (size.Z * 0.5f);

        Vector3[] c =
        [
            center - hx - hy - hz, center + hx - hy - hz, center + hx + hy - hz, center - hx + hy - hz,
            center - hx - hy + hz, center + hx - hy + hz, center + hx + hy + hz, center - hx + hy + hz
        ];
        (int a, int b, int cc, int d, Vector3 n, float uLen, float vLen)[] faces =
        [
            (3, 2, 6, 7,  up,    size.X, size.Z),
            (4, 5, 1, 0, -up,    size.X, size.Z),
            (5, 6, 2, 1,  right, size.Z, size.Y),
            (0, 3, 7, 4, -right, size.Z, size.Y),
            (4, 7, 6, 5,  fwd,   size.X, size.Y),
            (1, 2, 3, 0, -fwd,   size.X, size.Y)
        ];
        foreach (var f in faces)
        {
            uint baseV = (uint)data.SolidVertices.Count;
            data.SolidVertices.Add(MakeVert(c[f.a], f.n, new Vector2(0, 0), col, uv1, new Vector2(uvAlong, 0)));
            data.SolidVertices.Add(MakeVert(c[f.b], f.n, new Vector2(1, 0), col, uv1, new Vector2(uvAlong + f.uLen, 0)));
            data.SolidVertices.Add(MakeVert(c[f.cc], f.n, new Vector2(1, 1), col, uv1, new Vector2(uvAlong + f.uLen, f.vLen)));
            data.SolidVertices.Add(MakeVert(c[f.d], f.n, new Vector2(0, 1), col, uv1, new Vector2(uvAlong, f.vLen)));
            data.SolidIndices.Add(baseV); data.SolidIndices.Add(baseV + 1); data.SolidIndices.Add(baseV + 2);
            data.SolidIndices.Add(baseV); data.SolidIndices.Add(baseV + 2); data.SolidIndices.Add(baseV + 3);
        }
    }

    internal static void AddCylinderX(CraftMeshData data, Vector3 center, float radius, float width, int sides, Vector4 col, Vector2 uv1)
    {
        float hx = width * 0.5f;
        float circum = MathF.Tau * radius;
        for (int i = 0; i < sides; i++)
        {
            float a0 = i / (float)sides * MathF.Tau;
            float a1 = (i + 1) / (float)sides * MathF.Tau;
            Vector3 n0 = new(0f, MathF.Sin(a0), MathF.Cos(a0));
            Vector3 n1 = new(0f, MathF.Sin(a1), MathF.Cos(a1));
            Vector3 r0 = n0 * radius, r1 = n1 * radius;

            // Rim quad
            uint b = (uint)data.SolidVertices.Count;
            float v0 = (i / (float)sides) * circum, v1 = ((i + 1) / (float)sides) * circum;
            data.SolidVertices.Add(MakeVert(center + new Vector3(-hx, r0.Y, r0.Z), n0, new Vector2(0, 0), col, uv1, new Vector2(0, v0)));
            data.SolidVertices.Add(MakeVert(center + new Vector3( hx, r0.Y, r0.Z), n0, new Vector2(1, 0), col, uv1, new Vector2(width, v0)));
            data.SolidVertices.Add(MakeVert(center + new Vector3( hx, r1.Y, r1.Z), n1, new Vector2(1, 1), col, uv1, new Vector2(width, v1)));
            data.SolidVertices.Add(MakeVert(center + new Vector3(-hx, r1.Y, r1.Z), n1, new Vector2(0, 1), col, uv1, new Vector2(0, v1)));
            data.SolidIndices.Add(b); data.SolidIndices.Add(b + 1); data.SolidIndices.Add(b + 2);
            data.SolidIndices.Add(b); data.SolidIndices.Add(b + 2); data.SolidIndices.Add(b + 3);

            // Outer (+X) and inner (-X) disk triangles
            uint cOut = (uint)data.SolidVertices.Count;
            data.SolidVertices.Add(MakeVert(center + new Vector3(hx, 0, 0), Vector3.UnitX, new Vector2(0.5f, 0.5f), col, uv1, Vector2.Zero));
            data.SolidVertices.Add(MakeVert(center + new Vector3(hx, r0.Y, r0.Z), Vector3.UnitX, new Vector2(1, 0.5f), col, uv1, new Vector2(r0.Z, r0.Y)));
            data.SolidVertices.Add(MakeVert(center + new Vector3(hx, r1.Y, r1.Z), Vector3.UnitX, new Vector2(1, 1), col, uv1, new Vector2(r1.Z, r1.Y)));
            data.SolidIndices.Add(cOut); data.SolidIndices.Add(cOut + 2); data.SolidIndices.Add(cOut + 1);

            uint cIn = (uint)data.SolidVertices.Count;
            data.SolidVertices.Add(MakeVert(center + new Vector3(-hx, 0, 0), -Vector3.UnitX, new Vector2(0.5f, 0.5f), col, uv1, Vector2.Zero));
            data.SolidVertices.Add(MakeVert(center + new Vector3(-hx, r0.Y, r0.Z), -Vector3.UnitX, new Vector2(1, 0.5f), col, uv1, new Vector2(r0.Z, r0.Y)));
            data.SolidVertices.Add(MakeVert(center + new Vector3(-hx, r1.Y, r1.Z), -Vector3.UnitX, new Vector2(1, 1), col, uv1, new Vector2(r1.Z, r1.Y)));
            data.SolidIndices.Add(cIn); data.SolidIndices.Add(cIn + 1); data.SolidIndices.Add(cIn + 2);
        }
    }
}

/// <summary>Adjustable continuous vehicle wheel, hub &amp; suspension assembly (no voxel cells).</summary>
public sealed class ProceduralWheelAssembly
{
    public float Radius { get; set; } = 0.42f;
    public float Width { get; set; } = 0.28f;
    public float SuspensionTravel { get; set; } = 0.28f;
    public bool Steerable { get; set; } = true;
    public bool Driven { get; set; } = true;
    public int Revision { get; set; } = 1;

    public CraftMeshData BuildMesh(int totalMaterialSlots = 6)
    {
        var data = new CraftMeshData();
        int slots = Math.Max(1, totalMaterialSlots);
        Vector2 tireUv1 = new((5 + 0.5f) / slots, 0.5f);
        Vector2 hubUv1 = new((2 + 0.5f) / slots, 0.5f);
        ProceduralTrackAssembly.AddCylinderX(data, Vector3.Zero, Radius, Width, 16, new Vector4(0.18f, 0.19f, 0.21f, 1f), tireUv1);
        ProceduralTrackAssembly.AddCylinderX(data, Vector3.Zero, Radius * 0.52f, Width * 1.04f, 12, Vector4.One, hubUv1);
        data.Colliders.Add(new CraftColliderSlab(Vector3.Zero, Quaternion.Identity, new Vector3(Width, Radius * 2f, Radius * 2f), -1, HullSectorKind.Solid));
        return data;
    }
}

/// <summary>Adjustable airfoil wing, horizontal stabilizer, or vertical fin with metric UV2 and real aerodynamic area/aspect computation.</summary>
public sealed class ProceduralWingAssembly
{
    public float Span { get; set; } = 3.2f;
    public float RootChord { get; set; } = 1.65f;
    public float TipChord { get; set; } = 0.85f;
    public float ThicknessRatio { get; set; } = 0.12f;
    public float SweepDeg { get; set; } = 16f;
    public float DihedralDeg { get; set; } = 3f;
    public float ControlSurfaceFraction { get; set; } = 0.25f;
    public float ControlDeflectionDeg { get; set; } = 0f;
    public int Revision { get; set; } = 1;

    public void ComputeAerodynamics(out float areaM2, out float aspectRatio, out float liftSlopePerRad)
    {
        areaM2 = MathF.Max(0.1f, 0.5f * (RootChord + TipChord) * Span);
        aspectRatio = (Span * Span) / areaM2;
        // Prandtl finite-wing lift curve slope: 2*pi / (1 + 2/AR)
        liftSlopePerRad = (2f * MathF.PI) / (1f + 2f / MathF.Max(0.5f, aspectRatio));
    }

    public CraftMeshData BuildMesh(int totalMaterialSlots = 6)
    {
        var data = new CraftMeshData();
        int slots = Math.Max(1, totalMaterialSlots);
        Vector2 uv1 = new((2 + 0.5f) / slots, 0.5f); // AluminumAlloy
        float sweepRad = SweepDeg * (MathF.PI / 180f);
        float dihRad = DihedralDeg * (MathF.PI / 180f);

        // Airfoil cross-section sample points (normalized chord x in [-0.5..+0.5], half-thickness y)
        (float c, float y)[] foil =
        [
            ( 0.50f,  0.000f), // Leading edge (+Z)
            ( 0.25f,  0.500f), // Upper max camber
            (-0.10f,  0.380f),
            (-0.50f,  0.000f), // Trailing edge (-Z)
            (-0.10f, -0.260f),
            ( 0.25f, -0.340f)
        ];

        Vector3 tipOrigin = new(Span, MathF.Sin(dihRad) * Span, -MathF.Tan(sweepRad) * Span);
        float rootT = RootChord * ThicknessRatio;
        float tipT = TipChord * ThicknessRatio;

        int m = foil.Length;
        var rootPts = new Vector3[m];
        var tipPts = new Vector3[m];
        for (int i = 0; i < m; i++)
        {
            rootPts[i] = new Vector3(0f, foil[i].y * rootT, foil[i].c * RootChord);
            tipPts[i] = tipOrigin + new Vector3(0f, foil[i].y * tipT, foil[i].c * TipChord);
        }

        // Loft airfoil ribs from root to tip with metric UV2 (span metres, chord arc metres)
        float arc = 0f;
        for (int i = 0; i < m; i++)
        {
            int next = (i + 1) % m;
            Vector3 p0 = rootPts[i], p1 = tipPts[i], p2 = tipPts[next], p3 = rootPts[next];
            Vector3 n = Vector3.Cross(p1 - p0, p2 - p0);
            n = n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : Vector3.UnitY;
            float segArc = Vector3.Distance(p0, p3);
            uint b = (uint)data.SolidVertices.Count;
            data.SolidVertices.Add(ProceduralTrackAssembly.MakeVert(p0, n, new Vector2(0, 0), Vector4.One, uv1, new Vector2(0f, arc)));
            data.SolidVertices.Add(ProceduralTrackAssembly.MakeVert(p1, n, new Vector2(1, 0), Vector4.One, uv1, new Vector2(Span, arc)));
            data.SolidVertices.Add(ProceduralTrackAssembly.MakeVert(p2, n, new Vector2(1, 1), Vector4.One, uv1, new Vector2(Span, arc + segArc)));
            data.SolidVertices.Add(ProceduralTrackAssembly.MakeVert(p3, n, new Vector2(0, 1), Vector4.One, uv1, new Vector2(0f, arc + segArc)));
            data.SolidIndices.Add(b); data.SolidIndices.Add(b + 1); data.SolidIndices.Add(b + 2);
            data.SolidIndices.Add(b); data.SolidIndices.Add(b + 2); data.SolidIndices.Add(b + 3);
            arc += segArc;
        }

        // Tip cap
        uint tc = (uint)data.SolidVertices.Count;
        data.SolidVertices.Add(ProceduralTrackAssembly.MakeVert(tipOrigin, Vector3.UnitX, new Vector2(0.5f, 0.5f), Vector4.One, uv1, Vector2.Zero));
        for (int i = 0; i < m; i++)
            data.SolidVertices.Add(ProceduralTrackAssembly.MakeVert(tipPts[i], Vector3.UnitX, Vector2.Zero, Vector4.One, uv1, new Vector2(tipPts[i].Z, tipPts[i].Y)));
        for (int i = 0; i < m; i++)
        {
            data.SolidIndices.Add(tc);
            data.SolidIndices.Add(tc + 1 + (uint)i);
            data.SolidIndices.Add(tc + 1 + (uint)((i + 1) % m));
        }

        Vector3 mid = tipOrigin * 0.5f;
        float avgChord = (RootChord + TipChord) * 0.5f;
        float avgThick = MathF.Max(0.06f, (rootT + tipT) * 0.5f);
        data.Colliders.Add(new CraftColliderSlab(mid, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, dihRad), new Vector3(Span, avgThick, avgChord), -1, HullSectorKind.Solid));
        return data;
    }
}
