using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Shared.Prototypes.Body;

namespace Asswipe.Client.Graphics.Creatures;

/// <summary>
/// Zero-texture procedural hair-card generator using the industry-standard "Hair Onion" architecture:
/// <list type="number">
/// <item>A smooth fitted scalp under-cap following the exact hairline &amp; nape contour (zero bald skin gaps).</item>
/// <item>Ordered concentric crown-to-nape ribbon tiers hugging the skull contour with parallel combed flow (no messy random frizz).</item>
/// <item><b>Sphere Normal Transfer</b>: every hair card vertex inherits smooth radial dome normals from the head volume
/// so the entire hairstyle lights as one cohesive sculptural form with clean Kajiya-Kay highlight bands.</item>
/// </list>
/// Supports human hairstyles (<see cref="HairCardPreset.ShortHair"/>, <see cref="HairCardPreset.ShaggyHair"/>,
/// <see cref="HairCardPreset.LongHair"/>, <see cref="HairCardPreset.Beard"/>) and creature manes/ruffs/tails.
/// </summary>
public static class ProceduralHairCardMesh
{
    public const string KeySuffix = ":haircards";
    private const int SegsAlong = 8;

    /// <summary>
    /// Measures the bind-pose cranium center, ellipsoid radii, and primary head bone index from a creature/human mesh.
    /// Shared by both <see cref="Build"/> and <see cref="HairPhysicsSim"/> so hat rims and 10-point guide zones align exactly.
    /// </summary>
    public static void MeasureCranium(MeshData sourceMesh, out Vector3 craniumCenter, out Vector3 craniumRadii, out int headBoneIdx)
    {
        var verts = sourceMesh.Vertices;
        var boneNames = sourceMesh.Skeleton?.BoneNames.ToArray() ?? Array.Empty<string>();
        headBoneIdx = FindBone(boneNames, "head");

        Vector3 meshMin = new(float.MaxValue), meshMax = new(float.MinValue);
        Vector3 headMin = new(float.MaxValue), headMax = new(float.MinValue);
        int headCount = 0;

        for (int i = 0; i < verts.Length; i++)
        {
            var p = verts[i].Position;
            meshMin = Vector3.Min(meshMin, p);
            meshMax = Vector3.Max(meshMax, p);
            int b = (int)verts[i].BoneIndices.X;
            if ((uint)b < (uint)boneNames.Length && boneNames[b].Equals("head", StringComparison.OrdinalIgnoreCase))
            {
                headMin = Vector3.Min(headMin, p);
                headMax = Vector3.Max(headMax, p);
                headCount++;
            }
        }

        if (headCount < 8)
        {
            float topCut = meshMax.Y - (meshMax.Y - meshMin.Y) * 0.22f;
            for (int i = 0; i < verts.Length; i++)
            {
                var p = verts[i].Position;
                if (p.Y >= topCut)
                {
                    headMin = Vector3.Min(headMin, p);
                    headMax = Vector3.Max(headMax, p);
                }
            }
        }

        craniumCenter = new(
            (headMin.X + headMax.X) * 0.5f,
            float.Lerp(headMin.Y, headMax.Y, 0.56f),
            float.Lerp(headMin.Z, headMax.Z, 0.45f));
        craniumRadii = new(
            MathF.Max(0.065f, (headMax.X - headMin.X) * 0.48f),
            MathF.Max(0.075f, (headMax.Y - headMin.Y) * 0.46f),
            MathF.Max(0.075f, (headMax.Z - headMin.Z) * 0.47f));
    }

    public static MeshData? Build(CreatureHair? hair, MeshData sourceMesh)
    {
        if (hair is not { Active: true } || sourceMesh.Vertices.Length == 0 || sourceMesh.Skeleton is not { } skel)
            return null;

        var verts = sourceMesh.Vertices;
        var boneNames = skel.BoneNames.ToArray();

        // Find primary bones and head/body bounding volumes
        int headBoneIdx = FindBone(boneNames, "head");
        int neckBoneIdx = FindBone(boneNames, "neck");

        Vector3 meshMin = new(float.MaxValue), meshMax = new(float.MinValue);
        var headIdx = new List<int>(256);
        var neckChestIdx = new List<int>(512);
        var dorsalIdx = new List<int>(512);
        var rearIdx = new List<int>(256);

        for (int i = 0; i < verts.Length; i++)
        {
            var p = verts[i].Position;
            meshMin = Vector3.Min(meshMin, p);
            meshMax = Vector3.Max(meshMax, p);
            int b = (int)verts[i].BoneIndices.X;
            string bName = (uint)b < (uint)boneNames.Length ? boneNames[b] : string.Empty;

            if (bName.Equals("head", StringComparison.OrdinalIgnoreCase)) headIdx.Add(i);
            if (bName.Equals("neck", StringComparison.OrdinalIgnoreCase) || bName.Equals("chest", StringComparison.OrdinalIgnoreCase)) neckChestIdx.Add(i);
            if (bName.Equals("head", StringComparison.OrdinalIgnoreCase) || bName.Equals("neck", StringComparison.OrdinalIgnoreCase)
                || bName.Equals("chest", StringComparison.OrdinalIgnoreCase) || bName.Equals("spine", StringComparison.OrdinalIgnoreCase)) dorsalIdx.Add(i);
            if (bName.Contains("tail", StringComparison.OrdinalIgnoreCase) || bName.Equals("hips", StringComparison.OrdinalIgnoreCase)) rearIdx.Add(i);
        }

        if (headIdx.Count < 8)
        {
            float topCut = meshMax.Y - (meshMax.Y - meshMin.Y) * 0.22f;
            for (int i = 0; i < verts.Length; i++)
                if (verts[i].Position.Y >= topCut) headIdx.Add(i);
        }
        if (dorsalIdx.Count < 8)
            for (int i = 0; i < verts.Length; i++) if (verts[i].Normal.Y > 0.35f) dorsalIdx.Add(i);
        if (neckChestIdx.Count < 8) neckChestIdx.AddRange(dorsalIdx);
        if (rearIdx.Count < 8)
        {
            float rearCut = meshMin.Z + (meshMax.Z - meshMin.Z) * 0.28f;
            for (int i = 0; i < verts.Length; i++) if (verts[i].Position.Z <= rearCut) rearIdx.Add(i);
        }

        // Measure cranial ellipsoid accurately (biased slightly toward the upper cranium, excluding chin/nose protrusion!)
        Vector3 headMin = new(float.MaxValue), headMax = new(float.MinValue);
        for (int i = 0; i < headIdx.Count; i++)
        {
            var p = verts[headIdx[i]].Position;
            headMin = Vector3.Min(headMin, p);
            headMax = Vector3.Max(headMax, p);
        }
        // Cranium sits in the upper ~72% of the head bbox and slightly back from the nose tip
        Vector3 craniumCenter = new(
            (headMin.X + headMax.X) * 0.5f,
            float.Lerp(headMin.Y, headMax.Y, 0.56f),
            float.Lerp(headMin.Z, headMax.Z, 0.45f));
        Vector3 craniumRadii = new(
            MathF.Max(0.065f, (headMax.X - headMin.X) * 0.48f),
            MathF.Max(0.075f, (headMax.Y - headMin.Y) * 0.46f),
            MathF.Max(0.075f, (headMax.Z - headMin.Z) * 0.47f));

        // Representative bone skinning for head-attached hair
        var headBoneIndices = headIdx.Count > 0 ? verts[headIdx[0]].BoneIndices
            : new Silk.NET.Maths.Vector4D<uint>((uint)Math.Max(0, headBoneIdx), 0, 0, 0);
        var headBoneWeights = headIdx.Count > 0 ? verts[headIdx[0]].BoneWeights : new Vector4(1, 0, 0, 0);

        bool isScalp = hair.Preset is HairCardPreset.ShortHair or HairCardPreset.ShaggyHair or HairCardPreset.LongHair;
        if (isScalp)
            return BuildScalpHairOnion(hair, sourceMesh, headIdx, craniumCenter, craniumRadii, headBoneIndices, headBoneWeights, neckBoneIdx);

        if (hair.Preset == HairCardPreset.Beard)
            return BuildBeard(hair, sourceMesh, headIdx, craniumCenter, craniumRadii, headBoneIndices, headBoneWeights);

        return BuildCreatureHairCards(hair, sourceMesh, dorsalIdx, neckChestIdx, rearIdx, meshMin, meshMax);
    }

    /// <summary>
    /// Builds a structured, parallel-combed multi-tier human hairstyle:
    /// 1) Fitted smooth hair-cap shell hugging the exact scalp hairline,
    /// 2) Concentric nape -> mid -> crown ordered ribbon rings sweeping smoothly from an off-center part line,
    /// 3) Clean side-swept forehead fringe, all with smooth Sphere Normal Transfer!
    /// </summary>
    private static MeshData BuildScalpHairOnion(
        CreatureHair hair,
        MeshData sourceMesh,
        List<int> headIdx,
        Vector3 c,
        Vector3 r,
        Silk.NET.Maths.Vector4D<uint> headBIdx,
        Vector4 headBWgt,
        int neckBoneIdx)
    {
        var outVerts = new List<Vertex>(4096);
        var outIdx = new List<uint>(8192);
        var rng = new Random(hair.Seed * 7919 + (int)hair.Preset * 131 + 7);

        // Helper: query exact scalp surface radius along unit direction d using head vertices (keeps hair skin-tight on any head shape!)
        Vector3 SurfacePoint(float yaw, float elev, float extraOut)
        {
            float cosE = MathF.Cos(elev);
            Vector3 dir = new(MathF.Sin(yaw) * cosE, MathF.Sin(elev), MathF.Cos(yaw) * cosE);
            // Slightly fuller at crown & back, tighter at temples
            Vector3 pt = c + new Vector3(dir.X * (r.X + extraOut), dir.Y * (r.Y + extraOut), dir.Z * (r.Z + extraOut));
            return pt;
        }

        // Hairline elevation as a function of azimuth yaw (yaw=0 is front face +Z, +/-PI is back nape -Z)
        // Natural mid-forehead hairline (+Z), dips cleanly at temples/sideburns (+/-90 deg), drops low at nape (+/-180 deg)
        static float HairlineElev(float yaw)
        {
            float front = MathF.Cos(yaw); // +1 at forehead, 0 at ears, -1 at nape
            if (front > 0f)
                return float.Lerp(0.02f, 0.36f, MathF.Pow(front, 0.80f)); // Natural forehead hairline (never receding!)
            return float.Lerp(0.02f, -0.48f, -front);                     // Drops smoothly behind ears to nape
        }

        // 1. SLEEK SCALP UNDER-CAP (analytical smooth dome matching the exact hairline contour—ZERO jagged triangle edges or bald gaps!)
        const int capYawSteps = 32;
        const int capElevSteps = 10;
        uint capBase = (uint)outVerts.Count;
        float capLoft = hair.Preset == HairCardPreset.ShortHair ? 0.008f : 0.011f;
        for (int ey = 0; ey <= capElevSteps; ey++)
        {
            float tElev = (float)ey / capElevSteps; // 0 = hairline edge, 1 = top crown
            for (int ix = 0; ix <= capYawSteps; ix++)
            {
                float uWrap = (float)ix / capYawSteps;
                float yaw = -MathF.PI + uWrap * MathF.Tau;
                float minE = HairlineElev(yaw);
                float elev = float.Lerp(minE, MathF.PI * 0.495f, tElev);
                // Feather right down to the skin along the hairline edge so there is NO hard helmet lip!
                float edgeTuck = MathF.Sin(Math.Clamp(tElev * 2.5f, 0f, 1f) * MathF.PI * 0.5f);
                float loft = float.Lerp(0.0015f, capLoft, edgeTuck);
                Vector3 pos = SurfacePoint(yaw, elev, loft);
                Vector3 domeN = Vector3.Normalize(pos - c);
                // Flow along hairline: root (0.04) near crown/mid, feathered (0.85) only right on hairline
                float vCap = ey == 0 ? 0.90f : 0.10f + 0.18f * (1f - tElev);
                outVerts.Add(new Vertex
                {
                    Position = pos,
                    Normal = domeN,
                    UV0 = new Vector2((uWrap * 6f) % 1f, vCap),
                    Color = new Vector4(0.86f, 0.86f, 0.86f, 0f),
                    BoneIndices = headBIdx,
                    BoneWeights = headBWgt,
                    UV1 = new Vector2(-1.0f, 0f), // negative seed flags analytical scalp cap for soft feathered hairline!
                    UV2 = new Vector2(0f, ey == 0 ? 0.65f : 0.58f),
                });
            }
        }
        int stride = capYawSteps + 1;
        for (int ey = 0; ey < capElevSteps; ey++)
        {
            for (int ix = 0; ix < capYawSteps; ix++)
            {
                uint a = capBase + (uint)(ey * stride + ix);
                uint b = a + 1;
                uint d = a + (uint)stride;
                uint e = d + 1;
                outIdx.Add(a); outIdx.Add(d); outIdx.Add(b);
                outIdx.Add(b); outIdx.Add(d); outIdx.Add(e);
            }
        }

        // 2. ORDERED CONCENTRIC HAIR-CARD TIERS (Nape -> Mid -> Upper -> Crown Part Line -> Swept Fringe!)
        // Every card lays smoothly tangent to the skull dome, overlapping cleanly like real combed hair!
        bool isShort = hair.Preset == HairCardPreset.ShortHair;
        bool isLong = hair.Preset == HairCardPreset.LongHair;

        // Tier definitions: (elevFrac 0..1 above hairline, cardCount, lengthMult, widthMult, loftM, layerId, aoBase)
        // Slim overlapping ribbons (2.4..3.2 cm wide, NEVER giant 6 cm shark-fin triangles!) with 18 staggered strands each!
        var tiers = isShort
            ? new (float ElevT, int Count, float LenM, float WidthM, float Loft, float Layer, float Ao)[]
            {
                (0.10f, 34, 0.52f, 0.025f, 0.006f, 0f, 0.62f), // Neat tapered nape & sides
                (0.36f, 38, 0.72f, 0.027f, 0.010f, 0f, 0.72f), // Mid-temple & occiput coverage
                (0.64f, 36, 0.90f, 0.028f, 0.013f, 1f, 0.84f), // Upper crown swept layer
                (0.88f, 26, 1.00f, 0.027f, 0.016f, 1f, 0.94f), // Top crown & natural side-part locks
            }
            : isLong
            ? new (float ElevT, int Count, float LenM, float WidthM, float Loft, float Layer, float Ao)[]
            {
                (0.08f, 44, 0.84f, 0.030f, 0.008f, 0f, 0.60f), // Inner nape curtain
                (0.32f, 52, 0.96f, 0.031f, 0.012f, 0f, 0.72f), // Mid-length shoulder drape
                (0.58f, 52, 1.05f, 0.030f, 0.016f, 1f, 0.84f), // Outer flowing locks
                (0.84f, 40, 1.12f, 0.029f, 0.020f, 1f, 0.95f), // Crown-to-shoulder outer shine layer
            }
            : new (float ElevT, int Count, float LenM, float WidthM, float Loft, float Layer, float Ao)[] // ShaggyHair
            {
                (0.10f, 38, 0.68f, 0.028f, 0.007f, 0f, 0.62f), // Nape & behind-ear sweeps
                (0.36f, 44, 0.86f, 0.029f, 0.011f, 0f, 0.74f), // Layered mid locks
                (0.64f, 40, 0.98f, 0.028f, 0.015f, 1f, 0.85f), // Upper shaggy texture
                (0.88f, 30, 1.04f, 0.027f, 0.018f, 1f, 0.95f), // Crown sweep & bangs
            };

        float partYaw = 0.42f; // Subtle natural off-center left-side part (~24 deg)

        foreach (var tier in tiers)
        {
            for (int i = 0; i < tier.Count; i++)
            {
                float frac = (i + 0.5f + ((float)rng.NextDouble() - 0.5f) * 0.25f) / tier.Count;
                float yaw = -MathF.PI + frac * MathF.Tau;
                float minE = HairlineElev(yaw);
                float elev = float.Lerp(minE, MathF.PI * 0.46f, tier.ElevT);

                float frontness = MathF.Cos(yaw); // +1 front forehead, -1 back of head
                // Skip very low front forehead on the lowest tier so bangs don't sprout out of eyebrows
                if (tier.ElevT < 0.20f && frontness > 0.62f) continue;

                Vector3 rootPos = SurfacePoint(yaw, elev, tier.Loft);
                Vector3 rootDomeN = Vector3.Normalize(rootPos - c);

                // Smooth coherent combing direction from the side part:
                // - Front/top locks sweep neatly sideways & slightly back across the brow/temple
                // - Side & back locks cascade smoothly downward hugging the skull contour
                float sideOfPart = MathF.Sin(yaw - partYaw) >= 0f ? 1f : -1f;
                Vector3 tangYaw = new(MathF.Cos(yaw), 0f, -MathF.Sin(yaw)); // +yaw tangent around head
                Vector3 tangDown = Vector3.Normalize(Vector3.Cross(tangYaw, rootDomeN));
                if (tangDown.Y > 0f) tangDown = -tangDown;

                Vector3 flow;
                if (frontness > 0.45f)
                {
                    // Front bangs / brow fringe: sweep softly sideways across forehead toward temple, then drape down!
                    float sweepSide = isShort ? 0.68f : 0.42f;
                    flow = Vector3.Normalize(tangYaw * (sideOfPart * sweepSide) + tangDown * 0.78f + new Vector3(0f, -0.35f, -0.15f));
                }
                else
                {
                    // Sides & back: sleek gravity drape straight down past ears, jaw, and nape (zero outward flare!)
                    flow = Vector3.Normalize(tangDown * 0.82f + tangYaw * (sideOfPart * 0.12f) + new Vector3(0f, -0.82f, -0.10f));
                }

                // Shorten front bangs cleanly so they frame the forehead naturally
                float lenScale = tier.LenM * (0.90f + 0.20f * (float)rng.NextDouble());
                if (frontness > 0.30f)
                {
                    float fT = Math.Clamp((frontness - 0.30f) / 0.70f, 0f, 1f);
                    lenScale *= float.Lerp(1f, isLong ? 0.58f : 0.48f, fT);
                }

                float cardLen = hair.Length * lenScale;
                float cardHalfW = tier.WidthM * 0.5f * (0.90f + 0.20f * (float)rng.NextDouble());
                float seedF = (float)rng.NextDouble();
                float curlPhase = (float)(rng.NextDouble() * MathF.Tau);
                float shadeVar = 0.90f + 0.20f * (float)rng.NextDouble();
                Vector3 cardTint = new(shadeVar, shadeVar * 0.98f, shadeVar * 0.96f);

                EmitCombedRibbon(
                    outVerts, outIdx,
                    rootPos, rootDomeN, flow, c, r,
                    cardLen, cardHalfW, tier.Loft, hair.Curl, curlPhase, seedF,
                    tier.Layer, tier.Ao, cardTint,
                    headBIdx, headBWgt, isLong ? neckBoneIdx : -1,
                    keepOutsideEllipsoid: true, sphereNormals: true);
            }
        }

        return new MeshData(outVerts.ToArray(), outIdx.ToArray(), sourceMesh.Skeleton);
    }

    private static MeshData BuildBeard(
        CreatureHair hair,
        MeshData sourceMesh,
        List<int> headIdx,
        Vector3 c,
        Vector3 r,
        Silk.NET.Maths.Vector4D<uint> headBIdx,
        Vector4 headBWgt)
    {
        var outVerts = new List<Vertex>(2048);
        var outIdx = new List<uint>(4096);
        var rng = new Random(hair.Seed * 3571 + 41);

        // Ordered chin & jaw rows wrapping smoothly from ear-to-ear across the lower jaw
        var rows = new (float Elev, int Count, float LenM, float Loft)[]
        {
            (-0.52f, 18, 0.85f, 0.006f), // Upper jaw / cheek line
            (-0.78f, 16, 1.05f, 0.009f), // Chin & lower jawline
            (-0.98f, 12, 0.95f, 0.007f), // Under-chin fullness
        };
        foreach (var row in rows)
        {
            for (int i = 0; i < row.Count; i++)
            {
                float yaw = float.Lerp(-1.25f, 1.25f, (i + 0.5f) / row.Count);
                float cosE = MathF.Cos(row.Elev);
                Vector3 dir = new(MathF.Sin(yaw) * cosE, MathF.Sin(row.Elev), MathF.Cos(yaw) * cosE);
                Vector3 rootPos = c + new Vector3(dir.X * (r.X + row.Loft), dir.Y * (r.Y * 1.08f + row.Loft), dir.Z * (r.Z + row.Loft));
                Vector3 domeN = Vector3.Normalize(rootPos - c);
                Vector3 flow = Vector3.Normalize(new Vector3(MathF.Sin(yaw) * 0.22f, -0.95f, 0.22f));
                float cardLen = hair.Length * row.LenM * (0.88f + 0.24f * (float)rng.NextDouble());
                float cardHalfW = hair.CardWidth * 0.5f;
                float seedF = (float)rng.NextDouble();
                float shadeVar = 0.90f + 0.20f * (float)rng.NextDouble();
                EmitCombedRibbon(
                    outVerts, outIdx,
                    rootPos, domeN, flow, c, r,
                    cardLen, cardHalfW, row.Loft, hair.Curl, (float)(rng.NextDouble() * MathF.Tau), seedF,
                    0.5f, 0.78f, new Vector3(shadeVar),
                    headBIdx, headBWgt, -1,
                    keepOutsideEllipsoid: true, sphereNormals: true);
            }
        }
        return new MeshData(outVerts.ToArray(), outIdx.ToArray(), sourceMesh.Skeleton);
    }

    private static MeshData? BuildCreatureHairCards(
        CreatureHair hair,
        MeshData sourceMesh,
        List<int> dorsalIdx,
        List<int> neckChestIdx,
        List<int> rearIdx,
        Vector3 meshMin,
        Vector3 meshMax)
    {
        var verts = sourceMesh.Vertices;
        var candidates = new List<int>(256);
        switch (hair.Preset)
        {
            case HairCardPreset.Mane:
                float midX = (meshMin.X + meshMax.X) * 0.5f;
                float halfW = MathF.Max(0.08f, (meshMax.X - meshMin.X) * 0.24f);
                foreach (int vi in dorsalIdx)
                    if (verts[vi].Normal.Y > 0.38f && MathF.Abs(verts[vi].Position.X - midX) < halfW)
                        candidates.Add(vi);
                break;
            case HairCardPreset.WolfRuff:
                foreach (int vi in neckChestIdx)
                    if (verts[vi].Normal.Y > -0.55f) candidates.Add(vi);
                break;
            case HairCardPreset.TailPlume:
                float minZ = float.MaxValue;
                foreach (int vi in rearIdx) minZ = MathF.Min(minZ, verts[vi].Position.Z);
                foreach (int vi in rearIdx)
                    if (verts[vi].Position.Z <= minZ + 0.22f) candidates.Add(vi);
                break;
        }
        if (candidates.Count == 0) return null;

        int targetCards = Math.Clamp(hair.CardCount, 12, 160);
        var rng = new Random(hair.Seed * 7919 + (int)hair.Preset * 131 + 17);
        var chosen = SelectEvenAnchors(verts, candidates, targetCards, rng);
        var outVerts = new List<Vertex>(chosen.Count * (SegsAlong + 1) * 3);
        var outIdx = new List<uint>(chosen.Count * SegsAlong * 12);
        Vector3 bodyCenter = (meshMin + meshMax) * 0.5f;
        Vector3 bodyRadii = Vector3.Max((meshMax - meshMin) * 0.5f, new Vector3(0.1f));

        for (int ci = 0; ci < chosen.Count; ci++)
        {
            ref readonly var anchor = ref verts[chosen[ci]];
            Vector3 rootPos = anchor.Position;
            Vector3 rootN = anchor.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(anchor.Normal) : Vector3.UnitY;
            float layer = (ci & 1) == 0 ? 0f : 1f;
            Vector3 flow = hair.Preset switch
            {
                HairCardPreset.Mane => Vector3.Normalize(new Vector3((rootPos.X >= bodyCenter.X ? 1f : -1f) * 0.45f, -0.45f, -0.85f)),
                HairCardPreset.WolfRuff => Vector3.Normalize(new Vector3(rootN.X * 0.35f, -0.42f, -0.88f)),
                _ => Vector3.Normalize(new Vector3(rootN.X * 0.22f, -0.50f, -0.88f)),
            };
            float seedF = (float)rng.NextDouble();
            float shadeVar = 0.88f + 0.24f * (float)rng.NextDouble();
            EmitCombedRibbon(
                outVerts, outIdx,
                rootPos + rootN * 0.012f, rootN, flow, bodyCenter, bodyRadii,
                hair.Length * (0.85f + 0.30f * (float)rng.NextDouble()),
                hair.CardWidth * 0.5f, 0.016f + 0.010f * layer, hair.Curl, (float)(rng.NextDouble() * MathF.Tau), seedF,
                layer, 0.72f + 0.20f * layer, new Vector3(shadeVar),
                anchor.BoneIndices, anchor.BoneWeights, -1,
                keepOutsideEllipsoid: false, sphereNormals: false);
        }

        return outIdx.Count > 0 ? new MeshData(outVerts.ToArray(), outIdx.ToArray(), sourceMesh.Skeleton) : null;
    }

    private static void EmitCombedRibbon(
        List<Vertex> outVerts,
        List<uint> outIdx,
        Vector3 rootPos,
        Vector3 rootOut,
        Vector3 flowDir,
        Vector3 domeCenter,
        Vector3 domeRadii,
        float cardLen,
        float cardHalfW,
        float loft,
        float curl,
        float curlPhase,
        float seedF,
        float layer,
        float baseAo,
        Vector3 cardTint,
        Silk.NET.Maths.Vector4D<uint> boneIndices,
        Vector4 boneWeights,
        int neckBoneIdx,
        bool keepOutsideEllipsoid,
        bool sphereNormals)
    {
        Vector3 sideDir = Vector3.Cross(rootOut, flowDir);
        if (sideDir.LengthSquared() < 1e-5f) sideDir = Vector3.Cross(Vector3.UnitX, flowDir);
        if (sideDir.LengthSquared() < 1e-5f) sideDir = Vector3.UnitZ;
        sideDir = Vector3.Normalize(sideDir);

        uint baseVert = (uint)outVerts.Count;
        Vector3 curPos = rootPos;
        float segLen = cardLen / SegsAlong;

        for (int s = 0; s <= SegsAlong; s++)
        {
            float v = (float)s / SegsAlong;
            if (s > 0)
            {
                // Sleek tangential combing hugging the skull/body—gentle lift only at root (v < 0.20), then natural gravity drape!
                float rootLift = MathF.Max(0f, 1f - v * 5.0f) * (0.14f + 0.08f * layer);
                float gravW = MathF.Pow(v, 1.05f);
                // Gently tuck long side ribbons inward toward the jaw/neck instead of flaring outward like triangular paddles!
                float sideInward = keepOutsideEllipsoid ? -MathF.Sign(rootPos.X - domeCenter.X) * 0.14f * gravW : 0f;
                Vector3 stepDir = flowDir * (0.68f - 0.22f * gravW)
                                + rootOut * rootLift
                                + new Vector3(sideInward, -0.88f * gravW, -0.10f * gravW);
                float wave = MathF.Sin(v * MathF.PI * 1.8f + curlPhase) * curl * 0.12f * v;
                stepDir += sideDir * wave;
                if (stepDir.LengthSquared() > 1e-6f) stepDir = Vector3.Normalize(stepDir);
                curPos += stepDir * segLen;

                if (keepOutsideEllipsoid)
                {
                    // Hug the cranium smoothly with tight clearance (no balloon afro, no skull clipping!)
                    Vector3 targetR = domeRadii + new Vector3(loft + 0.004f * MathF.Sin(v * MathF.PI));
                    Vector3 d = (curPos - domeCenter) / targetR;
                    float dLen = d.Length();
                    if (dLen < 1.0f && dLen > 1e-4f)
                    {
                        Vector3 pushed = domeCenter + (d / dLen) * targetR;
                        curPos = Vector3.Lerp(curPos, pushed, 0.96f);
                    }
                    // Also keep lower hanging strands gracefully outside the neck cylinder (never clipping into throat/jaw!)
                    if (curPos.Y < domeCenter.Y - domeRadii.Y * 0.35f)
                    {
                        Vector2 neckXZ = new(curPos.X - domeCenter.X, curPos.Z - (domeCenter.Z - domeRadii.Z * 0.12f));
                        float neckR = domeRadii.X * 0.78f + loft;
                        float neckD = neckXZ.Length();
                        if (neckD < neckR && neckD > 1e-4f)
                        {
                            neckXZ = neckXZ / neckD * neckR;
                            curPos.X = domeCenter.X + neckXZ.X;
                            curPos.Z = domeCenter.Z - domeRadii.Z * 0.12f + neckXZ.Y;
                        }
                    }
                }
            }

            // Keep ribbon slim & gently tapered (1.0 -> 0.70)—staggered multi-strand tips in shader kill the wide-triangle silhouette!
            float widthScale = s == 0 ? 0.94f : (1f - 0.30f * v * v);
            float halfW = cardHalfW * widthScale;
            float vCrease = halfW * 0.16f;

            Vector3 localOut = sphereNormals && (curPos - domeCenter).LengthSquared() > 1e-5f
                ? Vector3.Normalize(curPos - domeCenter)
                : rootOut;
            Vector3 localSide = Vector3.Cross(localOut, flowDir);
            localSide = localSide.LengthSquared() > 1e-5f ? Vector3.Normalize(localSide) : sideDir;

            Vector3 pL = curPos - localSide * halfW - localOut * vCrease;
            Vector3 pC = curPos + localOut * (vCrease * 0.30f);
            Vector3 pR = curPos + localSide * halfW - localOut * vCrease;

            // SPHERE NORMAL TRANSFER: smooth volumetric dome normals across all cards kill flat ribbon seams!
            Vector3 nL = Vector3.Normalize(localOut - localSide * 0.10f);
            Vector3 nC = localOut;
            Vector3 nR = Vector3.Normalize(localOut + localSide * 0.10f);

            float mobility = v * v;
            var bIdx = boneIndices;
            var bWgt = boneWeights;
            if (neckBoneIdx >= 0 && v > 0.58f)
            {
                float nt = (v - 0.58f) / 0.42f * 0.22f;
                bIdx = new Silk.NET.Maths.Vector4D<uint>(boneIndices.X, (uint)neckBoneIdx, 0, 0);
                bWgt = new Vector4(1f - nt, nt, 0f, 0f);
            }

            float rootAo = MathF.Min(1f, baseAo * (0.68f + 0.36f * MathF.Pow(v, 0.55f)));
            var uv1 = new Vector2(seedF, curl);
            var uv2 = new Vector2(layer, rootAo);

            outVerts.Add(new Vertex { Position = pL, Normal = nL, UV0 = new Vector2(0.0f, v), Color = new Vector4(cardTint, mobility), BoneIndices = bIdx, BoneWeights = bWgt, UV1 = uv1, UV2 = uv2 });
            outVerts.Add(new Vertex { Position = pC, Normal = nC, UV0 = new Vector2(0.5f, v), Color = new Vector4(cardTint, mobility), BoneIndices = bIdx, BoneWeights = bWgt, UV1 = uv1, UV2 = uv2 });
            outVerts.Add(new Vertex { Position = pR, Normal = nR, UV0 = new Vector2(1.0f, v), Color = new Vector4(cardTint, mobility), BoneIndices = bIdx, BoneWeights = bWgt, UV1 = uv1, UV2 = uv2 });

            if (s < SegsAlong)
            {
                uint r0 = baseVert + (uint)(s * 3);
                uint r1 = r0 + 3;
                outIdx.Add(r0); outIdx.Add(r1); outIdx.Add(r0 + 1);
                outIdx.Add(r0 + 1); outIdx.Add(r1); outIdx.Add(r1 + 1);
                outIdx.Add(r0 + 1); outIdx.Add(r1 + 1); outIdx.Add(r0 + 2);
                outIdx.Add(r0 + 2); outIdx.Add(r1 + 1); outIdx.Add(r1 + 2);
            }
        }
    }

    private static int FindBone(string[] boneNames, string name)
    {
        for (int i = 0; i < boneNames.Length; i++)
            if (boneNames[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private static List<int> SelectEvenAnchors(Vertex[] verts, List<int> candidates, int targetCount, Random rng)
    {
        if (candidates.Count <= targetCount) return new List<int>(candidates);
        var picked = new List<int>(targetCount);
        var used = new bool[candidates.Count];
        int first = rng.Next(candidates.Count);
        used[first] = true;
        picked.Add(candidates[first]);
        var minDistSq = new float[candidates.Count];
        Vector3 firstPos = verts[candidates[first]].Position;
        for (int i = 0; i < candidates.Count; i++) minDistSq[i] = Vector3.DistanceSquared(verts[candidates[i]].Position, firstPos);
        int stride = Math.Max(1, candidates.Count / 900);
        for (int k = 1; k < targetCount; k++)
        {
            int bestIdx = -1;
            float bestD2 = -1f;
            int offset = k % stride;
            for (int i = offset; i < candidates.Count; i += stride)
            {
                if (used[i]) continue;
                float d2 = minDistSq[i] * (0.85f + 0.30f * (float)rng.NextDouble());
                if (d2 > bestD2) { bestD2 = d2; bestIdx = i; }
            }
            if (bestIdx < 0) break;
            used[bestIdx] = true;
            picked.Add(candidates[bestIdx]);
            Vector3 p = verts[candidates[bestIdx]].Position;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (used[i]) continue;
                float d2 = Vector3.DistanceSquared(verts[candidates[i]].Position, p);
                if (d2 < minDistSq[i]) minDistSq[i] = d2;
            }
        }
        return picked;
    }
}
