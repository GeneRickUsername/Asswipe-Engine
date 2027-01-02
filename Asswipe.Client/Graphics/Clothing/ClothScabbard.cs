using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>
/// Procedural scabbard and holster generator reusing the <see cref="SoftPart"/> clothing pipeline.
/// Builds a watertight, double-walled tapered sheath with a visible hollow bore, rolled throat lip,
/// optional blade curvature, and procedural raised embossing ribs/welts.
/// <para>
/// Canonical local frame (100% aligned with <c>Sword.yml</c> and <c>InventorySystem.TrySlotWorld</c>):
/// <list type="bullet">
/// <item><c>+Z</c>: longitudinal bore axis from mouth (<c>Z = 0</c>) to tip/chape (<c>Z = Length</c>)</item>
/// <item><c>+Y</c>: wide blade-edge / crossguard axis (<c>±BladeWidth / 2</c>)</item>
/// <item><c>+X</c>: flat blade-face thickness axis (<c>±BladeDepth / 2</c>)</item>
/// </list>
/// When built for a <see cref="ClothBody"/> (Clothing Workshop / worn garment preview), the sheath is
/// positioned cleanly on the left hip along <see cref="ScabbardPhysicsModel.RestTubeDirLocal"/> and skinned
/// rigidly to the <c>hips</c> bone so <see cref="HardPart"/> lockets, chapes, bands, and embossing plaques
/// align 1:1 in both the Clothing Workshop and live <see cref="Asswipe.Client.Systems.Combat.ScabbardPhysicsSystem"/>!
/// </para>
/// </summary>
public static class ClothScabbard
{
    private const int RadialSteps = 28;
    private const int LengthSteps = 18;
    private const int BoreSteps = 6;

    /// <summary>
    /// Computes the canonical hip-local transform placing a scabbard's bore (<c>+Z</c> down tube, <c>+Y</c> blade edge)
    /// at the left-hip hanger pose used by <see cref="ScabbardPhysicsModel"/>.
    /// </summary>
    public static (Vector3 Origin, Quaternion Rotation) BoreToHipsPose(ClothBody body)
    {
        var rest = body.Rest("hips");
        var turn = body.RestTurn("hips");
        Vector3 localOrigin = ScabbardPhysicsModel.DefaultHingeLocal + ScabbardPhysicsModel.MouthOffsetLocal;
        Quaternion localRot = BoreRotation(ScabbardPhysicsModel.RestTubeDirLocal);
        return (rest.Translation + Vector3.Transform(localOrigin, turn), Quaternion.Normalize(turn * localRot));
    }

    /// <summary>
    /// Builds an orthonormal bore rotation whose local <c>+Z</c> points along <paramref name="tubeDir"/>
    /// and local <c>+Y</c> aligns with projected <see cref="Vector3.UnitY"/> (matching <c>InventorySystem.LookRotation(tubeDir, UnitY)</c>!).
    /// </summary>
    public static Quaternion BoreRotation(Vector3 tubeDir)
    {
        Vector3 fwd = tubeDir.LengthSquared() > 1e-8f ? Vector3.Normalize(tubeDir) : -Vector3.UnitY;
        Vector3 upHint = MathF.Abs(Vector3.Dot(fwd, Vector3.UnitY)) > 0.96f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 right = Vector3.Normalize(Vector3.Cross(upHint, fwd));
        Vector3 up = Vector3.Cross(fwd, right);
        var m = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X,    up.Y,    up.Z,    0f,
            fwd.X,   fwd.Y,   fwd.Z,   0f,
            0f,      0f,      0f,      1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    /// <summary>Builds a scabbard/holster skinned rigidly to the wearer's <c>hips</c> bone for the Clothing pipeline &amp; Workshop.</summary>
    public static MeshData Build(ClothBody body, SoftPart part, int layer)
    {
        var (origin, rot) = BoreToHipsPose(body);
        uint hipsBone = body.Bones.BoneInfo.TryGetValue("hips", out var h) ? h.Index : 0u;
        return BuildInternal(part, origin, rot, new Vector4D<uint>(hipsBone, 0, 0, 0), new Vector4(1f, 0f, 0f, 0f), skinned: true);
    }

    /// <summary>Builds a standalone rigid scabbard/holster in canonical local bore space (<c>Z = 0..Length</c>, <c>+Y</c> edge, <c>+X</c> flat).</summary>
    public static MeshData BuildStandalone(SoftPart part) =>
        BuildInternal(part, Vector3.Zero, Quaternion.Identity, default, default, skinned: false);

    private static MeshData BuildInternal(
        SoftPart part,
        Vector3 origin,
        Quaternion rot,
        Vector4D<uint> boneIds,
        Vector4 boneWeights,
        bool skinned)
    {
        bool holster = part.Kind == SoftKind.Holster;
        float length = Math.Clamp(part.Length, 0.12f, 1.40f);
        float halfY = Math.Clamp(part.BladeWidth, 0.016f, 0.14f) * 0.5f;
        float halfX = Math.Clamp(part.BladeDepth, 0.008f, 0.06f) * 0.5f;
        float wall = Math.Clamp(part.Thickness, 0.0015f, 0.016f);
        float taper = Math.Clamp(part.Taper, 0.05f, 1.0f);
        float curve = holster ? 0f : Math.Clamp(part.Curve, -0.25f, 0.25f);
        float flare = Math.Clamp(part.ThroatFlare, 0f, 0.025f);
        float emboss = Math.Clamp(part.Emboss, 0f, 1f);
        float pattern = MathF.Max(0.5f, part.Pattern);

        var verts = new List<Vertex>((LengthSteps + BoreSteps + 4) * (RadialSteps + 1));
        var indices = new List<uint>((LengthSteps + BoreSteps + 4) * RadialSteps * 6);

        Vector3 ToSpace(Vector3 local) => origin + Vector3.Transform(local, rot);
        Vector3 ToNorm(Vector3 localN) => localN.LengthSquared() > 1e-10f ? Vector3.Normalize(Vector3.Transform(localN, rot)) : Vector3.UnitZ;

        // Evaluates cross-section radius (rx along X thinness, ry along Y blade edge) and centerline curve at normalized t in [0..1]
        void Profile(float t, bool outer, out float rx, out float ry, out float centerY, out float zPos)
        {
            // Realistic broadsword blade taper: holds ~88% full width along the parallel blade section (t = 0..0.72)
            // before tapering sharply into the point/chape (t = 0.72..1.00), matching Sword.yml's actual blade envelope!
            float tipFactor = t < 0.72f
                ? (t / 0.72f) * 0.22f
                : 0.22f + 0.78f * MathF.Pow((t - 0.72f) / 0.28f, 1.35f);
            float scaleY = float.Lerp(1f, taper, tipFactor);
            float scaleX = float.Lerp(1f, MathF.Max(0.32f, taper * 0.85f), tipFactor);

            // Holsters stay fuller in the upper body and pinch toward the muzzle
            if (holster)
            {
                scaleY = float.Lerp(1.06f, MathF.Max(0.35f, taper), MathF.Pow(t, 1.6f));
                scaleX = float.Lerp(1.02f, MathF.Max(0.55f, taper), MathF.Pow(t, 1.4f));
            }

            // Rolled throat collar flare right at mouth (t < 0.08)
            float lip = outer && t < 0.09f ? flare * MathF.Pow(1f - t / 0.09f, 1.6f) : 0f;

            rx = halfX * scaleX + (outer ? wall + lip : 0f);
            ry = halfY * scaleY + (outer ? wall + lip : 0f);
            centerY = curve * t * t;
            zPos = t * length;
        }

        // Cross-section point & outward normal at angle theta (0 = +X flat face, PI/2 = +Y blade edge)
        void RingPoint(float t, float theta, bool outer, out Vector3 p, out Vector3 n)
        {
            Profile(t, outer, out float rx, out float ry, out float cy, out float z);
            var (sin, cos) = MathF.SinCos(theta);

            // Lenticular sword profile: crisp beveled spine along +-Y, gently crowned flat faces along +-X
            float ax = MathF.Abs(cos);
            float ay = MathF.Abs(sin);
            float shapeX = MathF.Sign(cos) * MathF.Pow(ax, holster ? 0.82f : 0.90f);
            float shapeY = MathF.Sign(sin) * MathF.Pow(ay, holster ? 0.86f : 1.08f);

            float embossBoost = 0f;
            if (outer && emboss > 0.01f && t > 0.04f && t < 0.94f)
            {
                // 1) Raised central longitudinal spine rib along both flat faces (cos near +-1)
                float spine = MathF.Pow(ax, 14f) * 0.0022f;
                // 2) Raised stitched side welt seam along +-Y edges (sin near +-1)
                float welt = MathF.Pow(ay, 18f) * 0.0026f;
                // 3) Decorative embossed band grooves at 12%, 38%, and 82% of length
                float b1 = MathF.Exp(-MathF.Pow((t - 0.12f) / 0.018f, 2f));
                float b2 = MathF.Exp(-MathF.Pow((t - 0.38f) / 0.018f, 2f));
                float b3 = MathF.Exp(-MathF.Pow((t - 0.82f) / 0.018f, 2f));
                float bands = (b1 + b2 + b3) * 0.0018f;
                embossBoost = (spine + welt + bands) * emboss;
            }

            // Holster quick-draw angled cutout along the rear (+Y) mouth
            float zCut = holster && t < 0.18f && sin > 0f ? (1f - t / 0.18f) * sin * 0.024f : 0f;

            float x = shapeX * (rx + embossBoost);
            float y = cy + shapeY * (ry + embossBoost * 0.85f);
            p = new Vector3(x, y, z + zCut);

            // Analytical outward normal (flipped inward for hollow bore lining)
            Vector3 radial = new(cos / MathF.Max(rx, 1e-4f), sin / MathF.Max(ry, 1e-4f), 0f);
            float slopeZ = outer ? (t > 0.92f ? 0.35f : 0.02f) : 0f;
            radial.Z += slopeZ;
            n = radial.LengthSquared() > 1e-8f ? Vector3.Normalize(radial) : Vector3.UnitX;
            if (!outer) n = -n;
        }

        // Helper to emit a ring of RadialSteps+1 vertices
        int AddRing(float t, bool outer, float vCoord, Vector4 color)
        {
            int start = verts.Count;
            for (int r = 0; r <= RadialSteps; r++)
            {
                float u = r / (float)RadialSteps;
                float theta = u * MathF.Tau;
                RingPoint(t, theta, outer, out var lp, out var ln);
                verts.Add(new Vertex
                {
                    Position = ToSpace(lp),
                    Normal = ToNorm(ln),
                    UV = new Vector2(u, vCoord),
                    UV1 = Vertex.SlotUv(0, 1),
                    UV2 = new Vector2(u * 0.16f * pattern, vCoord * length * pattern),
                    Color = color,
                    BoneIndices = skinned ? boneIds : default,
                    BoneWeights = skinned ? boneWeights : default
                });
            }
            return start;
        }

        void ConnectRings(int r0, int r1, bool flip)
        {
            for (int k = 0; k < RadialSteps; k++)
            {
                uint a = (uint)(r0 + k);
                uint b = (uint)(r0 + k + 1);
                uint c = (uint)(r1 + k + 1);
                uint d = (uint)(r1 + k);
                if (flip)
                {
                    indices.Add(a); indices.Add(c); indices.Add(b);
                    indices.Add(a); indices.Add(d); indices.Add(c);
                }
                else
                {
                    indices.Add(a); indices.Add(b); indices.Add(c);
                    indices.Add(a); indices.Add(c); indices.Add(d);
                }
            }
        }

        // 1. Outer sheath body (t = 0..1)
        var outerCol = new Vector4(1f, 1f, 1f, 0f); // A=0 -> rigid (zero cloth wind flutter)
        int prevRing = -1;
        int outerMouthRing = 0;
        for (int s = 0; s <= LengthSteps; s++)
        {
            float t = s / (float)LengthSteps;
            int ring = AddRing(t, outer: true, vCoord: t, outerCol);
            if (s == 0) outerMouthRing = ring;
            if (prevRing >= 0) ConnectRings(prevRing, ring, flip: false);
            prevRing = ring;
        }

        // 2. Closed tapered tip cap at Z = Length + small rounded nose
        Profile(1f, outer: true, out _, out _, out float tipCy, out float tipZ);
        int tipIdx = verts.Count;
        verts.Add(new Vertex
        {
            Position = ToSpace(new Vector3(0f, tipCy, tipZ + wall * 1.4f)),
            Normal = ToNorm(Vector3.UnitZ),
            UV = new Vector2(0.5f, 1f),
            UV1 = Vertex.SlotUv(0, 1),
            UV2 = new Vector2(0.08f * pattern, length * pattern),
            Color = outerCol,
            BoneIndices = skinned ? boneIds : default,
            BoneWeights = skinned ? boneWeights : default
        });
        for (int k = 0; k < RadialSteps; k++)
        {
            indices.Add((uint)(prevRing + k));
            indices.Add((uint)(prevRing + k + 1));
            indices.Add((uint)tipIdx);
        }

        // 3. Rolled mouth rim bevel bridging outer mouth -> inner hollow bore
        var innerCol = new Vector4(0.32f, 0.30f, 0.28f, 0f); // Dark shadow inside the hollow bore!
        int innerMouthRing = AddRing(0f, outer: false, vCoord: 0f, innerCol);
        int rimOuter = verts.Count;
        for (int r = 0; r <= RadialSteps; r++)
        {
            var v = verts[outerMouthRing + r];
            v.Normal = ToNorm(-Vector3.UnitZ);
            verts.Add(v);
        }
        int rimInner = verts.Count;
        for (int r = 0; r <= RadialSteps; r++)
        {
            var v = verts[innerMouthRing + r];
            v.Normal = ToNorm(-Vector3.UnitZ);
            verts.Add(v);
        }
        ConnectRings(rimOuter, rimInner, flip: true);

        // 4. Inner hollow bore lining (goes 90% down so throat looks genuinely hollow when sword is drawn!)
        prevRing = innerMouthRing;
        for (int s = 1; s <= BoreSteps; s++)
        {
            float t = (s / (float)BoreSteps) * 0.90f;
            float shade = float.Lerp(0.32f, 0.08f, s / (float)BoreSteps);
            int ring = AddRing(t, outer: false, vCoord: t, new Vector4(shade, shade, shade, 0f));
            ConnectRings(prevRing, ring, flip: true);
            prevRing = ring;
        }
        // Close bottom of bore cavity
        Profile(0.90f, outer: false, out _, out _, out float boreCy, out float boreZ);
        int boreEnd = verts.Count;
        verts.Add(new Vertex
        {
            Position = ToSpace(new Vector3(0f, boreCy, boreZ)),
            Normal = ToNorm(-Vector3.UnitZ),
            UV = new Vector2(0.5f, 0.9f),
            UV1 = Vertex.SlotUv(0, 1),
            UV2 = Vector2.Zero,
            Color = new Vector4(0.06f, 0.06f, 0.06f, 0f),
            BoneIndices = skinned ? boneIds : default,
            BoneWeights = skinned ? boneWeights : default
        });
        for (int k = 0; k < RadialSteps; k++)
        {
            indices.Add((uint)(prevRing + k));
            indices.Add((uint)boreEnd);
            indices.Add((uint)(prevRing + k + 1));
        }

        // Recompute smooth outer surface normals so procedural embossing ribs & throat flare catch specular highlights cleanly
        RecomputeRangeNormals(verts, indices, 0, outerMouthRing + (LengthSteps + 1) * (RadialSteps + 1) + 1);

        return new MeshData(verts.ToArray(), indices.ToArray(), null);
    }

    private static void RecomputeRangeNormals(List<Vertex> verts, List<uint> indices, int startVert, int endVert)
    {
        var acc = new Vector3[endVert - startVert];
        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            int ia = (int)indices[i], ib = (int)indices[i + 1], ic = (int)indices[i + 2];
            if (ia < startVert || ia >= endVert || ib < startVert || ib >= endVert || ic < startVert || ic >= endVert) continue;
            var n = Vector3.Cross(verts[ib].Position - verts[ia].Position, verts[ic].Position - verts[ia].Position);
            acc[ia - startVert] += n;
            acc[ib - startVert] += n;
            acc[ic - startVert] += n;
        }
        // Weld seam normals (r = 0 and r = RadialSteps share the same position)
        int ringStride = RadialSteps + 1;
        for (int s = 0; s <= LengthSteps; s++)
        {
            int i0 = s * ringStride;
            int i1 = i0 + RadialSteps;
            if (i1 < acc.Length)
            {
                var seam = acc[i0] + acc[i1];
                acc[i0] = acc[i1] = seam;
            }
        }
        for (int i = 0; i < acc.Length; i++)
        {
            if (acc[i].LengthSquared() > 1e-12f)
            {
                var v = verts[startVert + i];
                v.Normal = Vector3.Normalize(acc[i]);
                verts[startVert + i] = v;
            }
        }
    }
}
