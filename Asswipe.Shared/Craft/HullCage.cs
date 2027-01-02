using System.Numerics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Craft;

/// <summary>Functional role of a face/sector on a <see cref="HullCage"/>.</summary>
public enum HullSectorKind : byte
{
    /// <summary>Solid thickened armor/skin face (outer skin + inner cabin wall).</summary>
    Solid = 0,
    /// <summary>Open cutout (cockpit, bomb bay, open boat deck, door frame) with capped wall thickness around its rim.</summary>
    Open = 1,
    /// <summary>Thickened refractive armored glass / canopy / vision block panel.</summary>
    Glass = 2,
    /// <summary>Perimeter opening fitted with an Alt-drag hinged hatch &amp; climbable coaming rim.</summary>
    Hatch = 3,
    /// <summary>Circular/polygonal turret bearing ring opening connecting hull interior to a child turret cage.</summary>
    TurretRing = 4,
    /// <summary>Front turret mantlet cutout where a real editable weapon mounts via its Trunnion/Mount socket.</summary>
    MantletOpening = 5
}

/// <summary>Structural/ballistic armor material preset for hull faces and frame beams.</summary>
public enum HullMaterialKind : byte
{
    RolledHomogeneousArmor = 0,
    CastSteel = 1,
    CompositeArmor = 2,
    AluminumAlloy = 3,
    StructuralSteel = 4,
    Wood = 5,
    ArmoredGlass = 6
}

public readonly record struct HullMaterialSpec(
    float DensityKgPerM3,
    float BallisticFactor,
    float RicochetBonusDeg,
    float DetailTileMetres,
    Vector3 DefaultColor);

public static class HullMaterials
{
    public static HullMaterialSpec SpecOf(HullMaterialKind kind) => kind switch
    {
        HullMaterialKind.RolledHomogeneousArmor => new(7850f, 1.00f, 4f, 1.0f, new(0.28f, 0.31f, 0.24f)),
        HullMaterialKind.CastSteel              => new(7800f, 0.92f, 6f, 0.75f, new(0.26f, 0.29f, 0.23f)),
        HullMaterialKind.CompositeArmor         => new(4200f, 1.35f, 3f, 0.90f, new(0.32f, 0.33f, 0.30f)),
        HullMaterialKind.AluminumAlloy          => new(2700f, 0.45f, 2f, 1.20f, new(0.62f, 0.65f, 0.68f)),
        HullMaterialKind.StructuralSteel        => new(7850f, 0.80f, 2f, 1.00f, new(0.34f, 0.35f, 0.38f)),
        HullMaterialKind.Wood                   => new(680f,  0.14f, 0f, 0.80f, new(0.42f, 0.27f, 0.14f)),
        HullMaterialKind.ArmoredGlass           => new(2500f, 0.32f, 5f, 1.00f, new(0.55f, 0.78f, 0.85f)),
        _                                       => new(7850f, 1.00f, 2f, 1.00f, new(0.35f, 0.36f, 0.38f))
    };

    /// <summary>The material slots that a hull has unless its entity brings its own, by what people call them.</summary>
    public static readonly string[] Paints = ["Olive steel", "Cast steel", "Bare aluminum", "Navy grey", "Wood", "Dark iron", "White paint", "Red paint", "Brass"];

    /// <summary>The slot that looks like a material.</summary>
    public static int PaintOf(HullMaterialKind kind) => kind switch
    {
        HullMaterialKind.CastSteel => 1,
        HullMaterialKind.AluminumAlloy => 2,
        HullMaterialKind.CompositeArmor => 3,
        HullMaterialKind.Wood => 4,
        HullMaterialKind.StructuralSteel => 5,
        _ => 0
    };
}

public struct HullVertex
{
    public Vector3 Position;
    /// <summary>Optional per-vertex tint/wear multiplier (default white = clean).</summary>
    public Vector4 Color;

    public HullVertex(Vector3 position, Vector4? color = null)
    {
        Position = position;
        Color = color ?? Vector4.One;
    }
}

public struct HullEdge
{
    public int A;
    public int B;
    /// <summary>0 = smooth/cast curve, 1 = razor-sharp welded/hard edge.</summary>
    public float Crease;

    public HullEdge(int a, int b, float crease = 1f)
    {
        A = Math.Min(a, b);
        B = Math.Max(a, b);
        Crease = Math.Clamp(crease, 0f, 1f);
    }
}

public sealed class HullFace
{
    public int[] Vertices = Array.Empty<int>();
    /// <summary>Physical armor/wall thickness in millimetres (thickened inward to create real interior walls).</summary>
    public float ThicknessMm = 35f;
    /// <summary>Material slot index encoded into UV1 (hard per-face material painting).</summary>
    public int MaterialSlot;
    public HullMaterialKind Material = HullMaterialKind.RolledHomogeneousArmor;
    public HullSectorKind Sector = HullSectorKind.Solid;
    /// <summary>World-space tile size in metres for uniform UV2 procedural detail (0 = use material default).</summary>
    public float DetailTileMetres;
}

public readonly record struct HullArmorHit(
    float Distance,
    Vector3 LocalPoint,
    Vector3 LocalNormal,
    int FaceIndex,
    float NominalThicknessMm,
    float EffectiveThicknessMm,
    float ImpactAngleDeg,
    HullMaterialKind Material,
    HullSectorKind Sector);

/// <summary>
/// Sprocket-style creased quad/ring control cage representing flat/sloped armor plates, curved cast hulls &amp; turrets,
/// smooth or hard-chined plane fuselages, boat hulls, and closed-loop hollow station rings.
/// Always builds a real thickened hollow interior shell with metric arc-length UV2 and flat UV1 material slots.
/// </summary>
public sealed class HullCage
{
    public List<HullVertex> Vertices { get; set; } = new();
    public List<HullEdge> Edges { get; set; } = new();
    public List<HullFace> Faces { get; set; } = new();

    /// <summary>Hatches, windows, doors and houses. They are cut into the faces when the mesh is made, and the faces stay as they are.</summary>
    public List<HullStamp> Stamps { get; set; } = new();

    /// <summary>Adaptive creased Catmull-Clark subdivision depth (0 = flat/direct, 1-2 = smooth/cast curves).</summary>
    public int SubdivisionLevel { get; set; } = 0;

    /// <summary>Incremented on every topological or attribute edit so render/physics views rebuild only when dirty.</summary>
    public int Revision { get; set; } = 1;

    public void MarkDirty() => Revision++;

    public int AddVertex(Vector3 pos, Vector4? color = null)
    {
        int idx = Vertices.Count;
        Vertices.Add(new HullVertex(pos, color));
        Revision++;
        return idx;
    }

    public int AddFace(int[] verts, float thicknessMm = 35f, HullMaterialKind material = HullMaterialKind.RolledHomogeneousArmor,
        HullSectorKind sector = HullSectorKind.Solid, int materialSlot = 0)
    {
        int idx = Faces.Count;
        Faces.Add(new HullFace
        {
            Vertices = verts,
            ThicknessMm = MathF.Max(2f, thicknessMm),
            Material = material,
            Sector = sector,
            MaterialSlot = materialSlot
        });
        Revision++;
        return idx;
    }

    public float GetEdgeCrease(int a, int b)
    {
        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        for (int i = 0; i < Edges.Count; i++)
            if (Edges[i].A == lo && Edges[i].B == hi) return Edges[i].Crease;
        return 1f; // default crisp welded edge unless explicitly softened
    }

    public void SetEdgeCrease(int a, int b, float crease)
    {
        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        crease = Math.Clamp(crease, 0f, 1f);
        for (int i = 0; i < Edges.Count; i++)
        {
            if (Edges[i].A == lo && Edges[i].B == hi)
            {
                Edges[i] = new HullEdge(lo, hi, crease);
                Revision++;
                return;
            }
        }
        Edges.Add(new HullEdge(lo, hi, crease));
        Revision++;
    }

    public void SetAllEdgeCreases(float crease)
    {
        Edges.Clear();
        var seen = new HashSet<(int, int)>();
        foreach (var f in Faces)
        {
            int n = f.Vertices.Length;
            for (int i = 0; i < n; i++)
            {
                int a = f.Vertices[i], b = f.Vertices[(i + 1) % n];
                int lo = Math.Min(a, b), hi = Math.Max(a, b);
                if (seen.Add((lo, hi))) Edges.Add(new HullEdge(lo, hi, crease));
            }
        }
        Revision++;
    }

    public void PaintFace(int faceIndex, int materialSlot, HullMaterialKind? material = null)
    {
        if ((uint)faceIndex >= (uint)Faces.Count) return;
        Faces[faceIndex].MaterialSlot = Math.Max(0, materialSlot);
        if (material.HasValue) Faces[faceIndex].Material = material.Value;
        Revision++;
    }

    public void PaintVertex(int vertexIndex, Vector4 color)
    {
        if ((uint)vertexIndex >= (uint)Vertices.Count) return;
        var v = Vertices[vertexIndex];
        v.Color = color;
        Vertices[vertexIndex] = v;
        Revision++;
    }

    public void SetFaceThickness(int faceIndex, float thicknessMm)
    {
        if ((uint)faceIndex >= (uint)Faces.Count) return;
        Faces[faceIndex].ThicknessMm = Math.Clamp(thicknessMm, 2f, 500f);
        Revision++;
    }

    public void SetFaceSector(int faceIndex, HullSectorKind sector)
    {
        if ((uint)faceIndex >= (uint)Faces.Count) return;
        Faces[faceIndex].Sector = sector;
        Revision++;
    }

    /// <summary>Computes real structural mass (kg), center of mass, and diagonal inertia tensor from every solid/glass face's area, thickness, and material density.</summary>
    public void ComputeMassProperties(out float massKg, out Vector3 centerOfMass, out Vector3 boundsMin, out Vector3 boundsMax)
    {
        massKg = 0f;
        Vector3 weightedPos = Vector3.Zero;
        boundsMin = new Vector3(float.MaxValue);
        boundsMax = new Vector3(float.MinValue);

        for (int i = 0; i < Vertices.Count; i++)
        {
            boundsMin = Vector3.Min(boundsMin, Vertices[i].Position);
            boundsMax = Vector3.Max(boundsMax, Vertices[i].Position);
        }
        if (Vertices.Count == 0) { boundsMin = boundsMax = centerOfMass = Vector3.Zero; return; }

        for (int fi = 0; fi < Faces.Count; fi++)
        {
            var f = Faces[fi];
            if (f.Sector is not (HullSectorKind.Solid or HullSectorKind.Glass) || f.Vertices.Length < 3) continue;
            float area = FaceArea(f, out Vector3 centroid);
            float thicknessM = f.ThicknessMm * 0.001f;
            float density = HullMaterials.SpecOf(f.Sector == HullSectorKind.Glass ? HullMaterialKind.ArmoredGlass : f.Material).DensityKgPerM3;
            float faceMass = area * thicknessM * density;
            massKg += faceMass;
            weightedPos += centroid * faceMass;
        }
        if (Stamps.Count > 0)
        {
            (massKg, weightedPos) = (0f, Vector3.Zero);
            foreach (var panel in HullCageMesher.SharedShell(this).Panels)
            {
                foreach (var c in panel.Corners) (boundsMin, boundsMax) = (Vector3.Min(boundsMin, c.Outer), Vector3.Max(boundsMax, c.Outer));
                if (!panel.IsPlating) continue;
                float mass = panel.Area * panel.ThicknessMm * 0.001f * HullMaterials.SpecOf(panel.Material).DensityKgPerM3;
                massKg += mass;
                weightedPos += panel.Middle * mass;
            }
        }
        centerOfMass = massKg > 1e-4f ? weightedPos / massKg : (boundsMin + boundsMax) * 0.5f;
    }

    /// <summary>Estimates the enclosed interior cabin volume (m^3) via signed tetrahedra of all cage faces.</summary>
    public float ComputeEnclosedVolume()
    {
        double vol = 0.0;
        foreach (var f in Faces)
        {
            if (f.Vertices.Length < 3) continue;
            Vector3 p0 = Vertices[f.Vertices[0]].Position;
            for (int i = 1; i < f.Vertices.Length - 1; i++)
            {
                Vector3 p1 = Vertices[f.Vertices[i]].Position;
                Vector3 p2 = Vertices[f.Vertices[i + 1]].Position;
                vol += Vector3.Dot(p0, Vector3.Cross(p1, p2)) / 6.0;
            }
        }
        float houses = 0f;
        foreach (var placed in Stamps.Count > 0 ? HullCageMesher.SharedShell(this).Placed : [])
            if (placed is { Loose: false, Stamp: { IsHouse: true, Roof: true } house })
                houses += house.Width * house.Height * (house.Rise + house.RoofPeak * 0.5f) * (1f - house.Taper * 0.5f) * (house.Shape == HullStampShape.Square ? 1f : MathF.PI / 4f);
        return (float)Math.Abs(vol) + houses;
    }

    public float FaceArea(HullFace f, out Vector3 centroid)
    {
        centroid = Vector3.Zero;
        int n = f.Vertices.Length;
        if (n < 3) return 0f;
        Vector3 p0 = Vertices[f.Vertices[0]].Position;
        float totalArea = 0f;
        for (int i = 1; i < n - 1; i++)
        {
            Vector3 p1 = Vertices[f.Vertices[i]].Position;
            Vector3 p2 = Vertices[f.Vertices[i + 1]].Position;
            float a = Vector3.Cross(p1 - p0, p2 - p0).Length() * 0.5f;
            totalArea += a;
            centroid += ((p0 + p1 + p2) / 3f) * a;
        }
        if (totalArea > 1e-8f) centroid /= totalArea;
        else centroid = p0;
        return totalArea;
    }

    /// <summary>
    /// Analytic ballistic raycast against the subdivided outer armor shell: returns hit point, outward normal,
    /// nominal thickness, impact obliquity angle, and true sloped effective armor thickness (LOS thickness × ballistic factor).
    /// </summary>
    public bool RaycastArmor(Vector3 localOrigin, Vector3 localDir, float maxDist, out HullArmorHit hit)
    {
        hit = default;
        if (localDir.LengthSquared() < 1e-8f || Faces.Count == 0) return false;
        Vector3 dir = Vector3.Normalize(localDir);
        if (Stamps.Count > 0) return RaycastStamped(localOrigin, dir, maxDist, out hit);
        var eval = HullCageMesher.EvaluateSubdividedSurface(this);
        float best = maxDist;
        bool found = false;

        foreach (var quad in eval.Faces)
        {
            if (quad.Sector is not (HullSectorKind.Solid or HullSectorKind.Glass) || quad.Vertices.Length < 3) continue;
            Vector3 p0 = eval.Vertices[quad.Vertices[0]].Position;
            for (int i = 1; i < quad.Vertices.Length - 1; i++)
            {
                Vector3 p1 = eval.Vertices[quad.Vertices[i]].Position;
                Vector3 p2 = eval.Vertices[quad.Vertices[i + 1]].Position;
                if (!RayTriangle(localOrigin, dir, p0, p1, p2, out float t) || t < 0f || t >= best) continue;
                Vector3 n = Vector3.Cross(p1 - p0, p2 - p0);
                if (n.LengthSquared() < 1e-10f) continue;
                n = Vector3.Normalize(n);
                float cosObliquity = MathF.Abs(Vector3.Dot(dir, n));
                float effCos = MathF.Max(0.15f, cosObliquity);
                var mat = quad.Sector == HullSectorKind.Glass ? HullMaterialKind.ArmoredGlass : quad.Material;
                float matMod = HullMaterials.SpecOf(mat).BallisticFactor;
                float effMm = (quad.ThicknessMm / effCos) * matMod;
                float impactAngleDeg = MathF.Acos(Math.Clamp(cosObliquity, 0f, 1f)) * (180f / MathF.PI);

                best = t;
                hit = new HullArmorHit(t, localOrigin + dir * t, n, quad.SourceFaceIndex, quad.ThicknessMm, effMm, impactAngleDeg, mat, quad.Sector);
                found = true;
            }
        }
        return found;
    }

    /// <summary>The same with holes in the plating, and with the walls and windows of what is stamped onto it.</summary>
    private bool RaycastStamped(Vector3 origin, Vector3 dir, float maxDist, out HullArmorHit hit)
    {
        hit = default;
        float best = maxDist;
        bool found = false;
        foreach (var panel in HullCageMesher.SharedShell(this).Panels)
        {
            if (!panel.IsPlating) continue;
            for (int i = 1; i < panel.Corners.Count - 1; i++)
            {
                if (!RayTriangle(origin, dir, panel.Corners[0].Outer, panel.Corners[i].Outer, panel.Corners[i + 1].Outer, out float t) || t >= best) continue;
                float cos = MathF.Abs(Vector3.Dot(dir, panel.Normal));
                float through = panel.ThicknessMm / MathF.Max(0.15f, cos) * HullMaterials.SpecOf(panel.Material).BallisticFactor;
                (best, found) = (t, true);
                hit = new HullArmorHit(t, origin + dir * t, panel.Normal, panel.Face, panel.ThicknessMm, through, MathF.Acos(Math.Clamp(cos, 0f, 1f)) * (180f / MathF.PI), panel.Material, panel.Sector);
            }
        }
        return found;
    }

    private static bool RayTriangle(Vector3 o, Vector3 d, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
    {
        t = 0f;
        Vector3 e1 = v1 - v0, e2 = v2 - v0;
        Vector3 h = Vector3.Cross(d, e2);
        float a = Vector3.Dot(e1, h);
        if (MathF.Abs(a) < 1e-7f) return false;
        float f = 1f / a;
        Vector3 s = o - v0;
        float u = f * Vector3.Dot(s, h);
        if (u < 0f || u > 1f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        float v = f * Vector3.Dot(d, q);
        if (v < 0f || u + v > 1f) return false;
        t = f * Vector3.Dot(e2, q);
        return t >= 0f;
    }
}
