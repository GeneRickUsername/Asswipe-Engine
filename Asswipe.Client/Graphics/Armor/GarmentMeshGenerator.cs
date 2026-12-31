using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Components.Combat;

namespace Asswipe.Client.Graphics.Armor;

/// <summary>
/// Procedural geometry generator for soft/fitted garment shells (shirts, pants, sleeves) and tensioned body-conforming
/// straps (bandoliers, harnesses, belts) with exact engine UV0 (0..1), UV1 (material slot X + variation Y), and UV2
/// (world-scale woven fabric/leather detail) channels.
/// </summary>
public static class GarmentMeshGenerator
{
    public readonly record struct StrapFrame(Vector3 Position, Vector3 Tangent, Vector3 Normal, Vector3 Binormal);

    /// <summary>
    /// Extracts a fitted, GPU-skinned garment mesh directly from the wearer's own bind-pose body mesh
    /// (<paramref name="sourceVertices"/> / <paramref name="sourceIndices"/>). Triangles dominated by
    /// <paramref name="targetBoneIndices"/> are extracted, inflated outward along seam-welded vertex normals by
    /// <paramref name="inflationMeters"/> so UV seams never crack open, and preserve the wearer's exact
    /// <see cref="Vertex.BoneIndices"/> and <see cref="Vertex.BoneWeights"/> for 1:1 skeletal deformation.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildFromWearerMesh(
        Vertex[] sourceVertices,
        uint[] sourceIndices,
        IReadOnlySet<uint> targetBoneIndices,
        float inflationMeters,
        Vector4 color,
        int materialSlot = 0,
        int materialSlots = 2,
        float minBoneWeight = 0.25f)
    {
        if (sourceVertices == null || sourceVertices.Length == 0 || sourceIndices == null || sourceIndices.Length < 3 || targetBoneIndices.Count == 0)
            return ([], []);

        int vCount = sourceVertices.Length;
        var weights = new float[vCount];
        for (int i = 0; i < vCount; i++)
        {
            ref readonly var v = ref sourceVertices[i];
            float w = 0f;
            if (targetBoneIndices.Contains(v.BoneIndices.X)) w += v.BoneWeights.X;
            if (targetBoneIndices.Contains(v.BoneIndices.Y)) w += v.BoneWeights.Y;
            if (targetBoneIndices.Contains(v.BoneIndices.Z)) w += v.BoneWeights.Z;
            if (targetBoneIndices.Contains(v.BoneIndices.W)) w += v.BoneWeights.W;
            weights[i] = w;
        }

        // First pass: collect triangles whose vertices are predominantly weighted to the garment's target bones.
        var keptTris = new List<uint>(sourceIndices.Length / 4);
        for (int i = 0; i + 2 < sourceIndices.Length; i += 3)
        {
            uint i0 = sourceIndices[i], i1 = sourceIndices[i + 1], i2 = sourceIndices[i + 2];
            if (i0 >= (uint)vCount || i1 >= (uint)vCount || i2 >= (uint)vCount) continue;

            float w0 = weights[i0], w1 = weights[i1], w2 = weights[i2];
            int hits = (w0 >= minBoneWeight ? 1 : 0) + (w1 >= minBoneWeight ? 1 : 0) + (w2 >= minBoneWeight ? 1 : 0);
            if (hits >= 2 || (w0 + w1 + w2) >= minBoneWeight * 2.5f)
            {
                keptTris.Add(i0);
                keptTris.Add(i1);
                keptTris.Add(i2);
            }
        }

        if (keptTris.Count < 3) return ([], []);

        // Average normals across coincident positions (UV seam vertices) so outward inflation never opens cracks.
        var seamNormals = new Dictionary<(int X, int Y, int Z), Vector3>(keptTris.Count / 2);
        static (int X, int Y, int Z) Quantize(Vector3 p) =>
            ((int)MathF.Round(p.X * 10000f), (int)MathF.Round(p.Y * 10000f), (int)MathF.Round(p.Z * 10000f));

        for (int i = 0; i < keptTris.Count; i++)
        {
            ref readonly var v = ref sourceVertices[keptTris[i]];
            var key = Quantize(v.Position);
            Vector3 n = v.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(v.Normal) : Vector3.UnitY;
            seamNormals[key] = seamNormals.TryGetValue(key, out var acc) ? acc + n : n;
        }

        // Second pass: compact used vertices, inflate outward along welded normals, preserve exact skinning weights.
        var remap = new Dictionary<uint, uint>(keptTris.Count / 2);
        var outVerts = new List<Vertex>(keptTris.Count / 2);
        var outIndices = new uint[keptTris.Count];
        Vector2 uv1 = new(Vertex.SlotUv(materialSlot, Math.Max(1, materialSlots)).X, 0.35f);

        for (int i = 0; i < keptTris.Count; i++)
        {
            uint srcIdx = keptTris[i];
            if (!remap.TryGetValue(srcIdx, out uint dstIdx))
            {
                ref readonly var v = ref sourceVertices[srcIdx];
                Vector3 acc = seamNormals[Quantize(v.Position)];
                Vector3 weldNormal = acc.LengthSquared() > 1e-6f
                    ? Vector3.Normalize(acc)
                    : (v.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(v.Normal) : Vector3.UnitY);

                dstIdx = (uint)outVerts.Count;
                remap[srcIdx] = dstIdx;
                outVerts.Add(new Vertex
                {
                    Position = v.Position + weldNormal * inflationMeters,
                    Normal = v.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(v.Normal) : weldNormal,
                    UV0 = v.UV0,
                    Color = color,
                    BoneIndices = v.BoneIndices,
                    BoneWeights = v.BoneWeights,
                    UV1 = uv1,
                    UV2 = v.UV0 * 6f,
                });
            }
            outIndices[i] = dstIdx;
        }

        return (outVerts.ToArray(), outIndices);
    }

    /// <summary>
    /// Fallback generator when a wearer has no CPU skinned body mesh: builds a smooth tapered cloth tube.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildClothSegment(
        float radiusStart,
        float radiusEnd,
        float length,
        Vector4 color,
        int materialSlot = 0,
        int materialSlots = 2,
        int radialSegments = 14,
        int heightRings = 4)
    {
        radialSegments = Math.Clamp(radialSegments, 6, 32);
        heightRings = Math.Clamp(heightRings, 2, 12);
        length = MathF.Max(0.02f, length);

        var verts = new List<Vertex>((heightRings + 1) * (radialSegments + 1));
        var indices = new List<uint>(heightRings * radialSegments * 6);
        Vector2 uv1 = new(Vertex.SlotUv(materialSlot, Math.Max(1, materialSlots)).X, 0.35f);

        for (int h = 0; h <= heightRings; h++)
        {
            float v = h / (float)heightRings;
            float y = (v - 0.5f) * length;
            // Subtle organic cloth drape swell in the middle of the sleeve/torso
            float swell = MathF.Sin(v * MathF.PI) * 0.004f;
            float r = float.Lerp(radiusStart, radiusEnd, v) + swell;
            float detailU = MathF.Max(0.05f, r * MathF.Tau) * 6f;

            for (int s = 0; s <= radialSegments; s++)
            {
                float u = s / (float)radialSegments;
                float theta = u * MathF.Tau;
                float cos = MathF.Cos(theta), sin = MathF.Sin(theta);
                var pos = new Vector3(r * cos, y, r * sin);
                var nrm = Vector3.Normalize(new Vector3(cos, (radiusStart - radiusEnd) / length * 0.35f, sin));
                verts.Add(new Vertex
                {
                    Position = pos,
                    Normal = nrm,
                    UV0 = new Vector2(u, v),
                    Color = color,
                    UV1 = uv1,
                    UV2 = new Vector2(u * detailU, v * length * 6f),
                });
            }
        }

        int stride = radialSegments + 1;
        for (int h = 0; h < heightRings; h++)
        {
            uint rowA = (uint)(h * stride);
            uint rowB = (uint)((h + 1) * stride);
            for (int s = 0; s < radialSegments; s++)
            {
                uint a0 = rowA + (uint)s, a1 = a0 + 1;
                uint b0 = rowB + (uint)s, b1 = b0 + 1;
                indices.Add(a0); indices.Add(a1); indices.Add(b0);
                indices.Add(a1); indices.Add(b1); indices.Add(b0);
            }
        }
        return (verts.ToArray(), indices.ToArray());
    }

    /// <summary>
    /// Shrink-wraps a procedural strap ribbon directly onto the wearer's own bind-pose body mesh
    /// (<paramref name="bodyVertices"/>), projecting each strap vertex onto the nearest body surface vertex +
    /// outward normal clearance and copying its exact <see cref="Vertex.BoneIndices"/> &amp; <see cref="Vertex.BoneWeights"/>
    /// so the strap hugs the character's silhouette with zero floating gaps and deforms 1:1 with the skeleton.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildStrapFromWearerMesh(
        Vertex[] bodyVertices,
        IReadOnlyList<Vector3> controlPoints,
        Vector3 center,
        float width,
        float thickness,
        float surfaceClearance,
        bool closedLoop,
        Vector4 color,
        int materialSlot = 0,
        int materialSlots = 2,
        int samplesPerSpan = 8)
    {
        var (verts, indices) = BuildStrapRibbon(controlPoints, center, width, thickness, closedLoop, color, materialSlot, materialSlots, samplesPerSpan);
        if (verts.Length == 0 || bodyVertices == null || bodyVertices.Length == 0) return (verts, indices);

        // Shrink-wrap each strap vertex onto the nearest body surface vertex, offsetting outer/inner faces cleanly.
        for (int i = 0; i < verts.Length; i++)
        {
            Vector3 p = verts[i].Position;
            int best = 0;
            float bestDistSq = float.MaxValue;
            for (int b = 0; b < bodyVertices.Length; b++)
            {
                float d2 = Vector3.DistanceSquared(p, bodyVertices[b].Position);
                if (d2 < bestDistSq) { bestDistSq = d2; best = b; }
            }
            ref readonly var bv = ref bodyVertices[best];
            Vector3 bn = bv.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(bv.Normal) : Vector3.Normalize(p - center);
            // Outer ribbon face sits at surfaceClearance + thickness; inner face sits right at surfaceClearance.
            bool outerFace = Vector3.Dot(verts[i].Normal, bn) >= 0f;
            float offset = surfaceClearance + (outerFace ? thickness : 0.0015f);
            verts[i].Position = bv.Position + bn * offset;
            verts[i].Normal = outerFace ? bn : -bn;
            verts[i].BoneIndices = bv.BoneIndices;
            verts[i].BoneWeights = bv.BoneWeights;
        }
        return (verts, indices);
    }

    /// <summary>
    /// Builds a closed or open beveled ribbon strap passing smoothly through <paramref name="controlPoints"/>
    /// (in local or world space) with outward normals oriented away from <paramref name="center"/>.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildStrapRibbon(
        IReadOnlyList<Vector3> controlPoints,
        Vector3 center,
        float width,
        float thickness,
        bool closedLoop,
        Vector4 color,
        int materialSlot = 0,
        int materialSlots = 2,
        int samplesPerSpan = 6)
    {
        if (controlPoints.Count < 2) return ([], []);
        int spans = closedLoop ? controlPoints.Count : controlPoints.Count - 1;
        int totalSamples = spans * Math.Clamp(samplesPerSpan, 2, 12);

        var frames = new StrapFrame[totalSamples + 1];
        for (int i = 0; i <= totalSamples; i++)
        {
            float t = i / (float)totalSamples;
            frames[i] = SampleStrap(controlPoints, center, closedLoop, t);
        }

        // Cross-section: 4-corner beveled leather strap rectangle (outer-L, outer-R, inner-R, inner-L)
        float hw = MathF.Max(0.005f, width * 0.5f);
        float ht = MathF.Max(0.002f, thickness * 0.5f);
        ReadOnlySpan<(float B, float N, Vector2 Nrm)> profile =
        [
            (-hw,  ht, new Vector2(-0.25f,  0.97f)),
            ( hw,  ht, new Vector2( 0.25f,  0.97f)),
            ( hw, -ht, new Vector2( 0.25f, -0.97f)),
            (-hw, -ht, new Vector2(-0.25f, -0.97f)),
        ];

        const int ringVerts = 5; // 4 corners + seam repeat
        var verts = new List<Vertex>((totalSamples + 1) * ringVerts);
        var indices = new List<uint>(totalSamples * 4 * 6);
        Vector2 uv1 = new(Vertex.SlotUv(materialSlot, Math.Max(1, materialSlots)).X, 0.22f);

        float arcLen = 0f;
        for (int i = 0; i <= totalSamples; i++)
        {
            if (i > 0) arcLen += Vector3.Distance(frames[i - 1].Position, frames[i].Position);
            var f = frames[i];
            float v0 = i / (float)totalSamples;
            for (int c = 0; c < ringVerts; c++)
            {
                var p = profile[c % 4];
                float u0 = c / 4f;
                Vector3 pos = f.Position + f.Binormal * p.B + f.Normal * p.N;
                Vector3 nrm = Vector3.Normalize(f.Binormal * p.Nrm.X + f.Normal * p.Nrm.Y);
                verts.Add(new Vertex
                {
                    Position = pos,
                    Normal = nrm,
                    UV0 = new Vector2(u0, v0),
                    Color = color,
                    UV1 = uv1,
                    UV2 = new Vector2(u0 * width * 10f, arcLen * 10f),
                });
            }
        }

        for (int i = 0; i < totalSamples; i++)
        {
            uint rowA = (uint)(i * ringVerts);
            uint rowB = (uint)((i + 1) * ringVerts);
            for (int c = 0; c < 4; c++)
            {
                uint a0 = rowA + (uint)c, a1 = a0 + 1;
                uint b0 = rowB + (uint)c, b1 = b0 + 1;
                indices.Add(a0); indices.Add(b0); indices.Add(a1);
                indices.Add(a1); indices.Add(b0); indices.Add(b1);
            }
        }
        return (verts.ToArray(), indices.ToArray());
    }

    /// <summary>Evaluates a smooth Catmull-Rom position, tangent, outward normal, and binormal at <paramref name="t"/> in [0..1].</summary>
    public static StrapFrame SampleStrap(IReadOnlyList<Vector3> pts, Vector3 center, bool closedLoop, float t)
    {
        int n = pts.Count;
        if (n < 2) return new StrapFrame(n == 1 ? pts[0] : Vector3.Zero, Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX);

        t = closedLoop ? ((t % 1f) + 1f) % 1f : Math.Clamp(t, 0f, 1f);
        int spans = closedLoop ? n : n - 1;
        float scaled = t * spans;
        int i1 = Math.Min(spans - 1, (int)MathF.Floor(scaled));
        float u = scaled - i1;

        Vector3 At(int idx) => closedLoop ? pts[(idx % n + n) % n] : pts[Math.Clamp(idx, 0, n - 1)];
        Vector3 p0 = At(i1 - 1), p1 = At(i1), p2 = At(i1 + 1), p3 = At(i1 + 2);

        Vector3 pos = CatmullRom(p0, p1, p2, p3, u);
        Vector3 tan = CatmullRomTangent(p0, p1, p2, p3, u);
        tan = tan.LengthSquared() > 1e-6f ? Vector3.Normalize(tan) : Vector3.UnitZ;

        Vector3 radial = pos - center;
        radial -= tan * Vector3.Dot(radial, tan);
        Vector3 nrm = radial.LengthSquared() > 1e-6f
            ? Vector3.Normalize(radial)
            : Vector3.Normalize(Vector3.Cross(tan, MathF.Abs(tan.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        Vector3 bin = Vector3.Normalize(Vector3.Cross(nrm, tan));
        return new StrapFrame(pos, tan, nrm, bin);
    }

    private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    private static Vector3 CatmullRomTangent(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t;
        return 0.5f * (
            (-p0 + p2) +
            2f * (2f * p0 - 5f * p1 + 4f * p2 - p3) * t +
            3f * (-p0 + 3f * p1 - 3f * p2 + p3) * t2);
    }
}
