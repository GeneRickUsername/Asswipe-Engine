using System.Numerics;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Shared.Nature;

/// <summary>
/// Grows a plant from its design. The same design and seed always make the same plant, and every part of it throws its own dice, so
/// that changing the leaves leaves the trunk as it is.
/// </summary>
public sealed class PlantGrower
{
    private const float Degrees = MathF.PI / 180f, GoldenAngle = 2.39996f;
    private const int StemSides = 18, ThinSides = 5, PrimaryBranchSides = 7, TwigSides = 4, RootSides = 10;

    private readonly record struct RootPlan(float Heading, float Reach, float Turn, float Weight);
    /// <summary>Hard cap on total leaf instances per plant so extreme slider combos + 3D leaf models can never OOM or stall impostor baking.</summary>
    private const int MaxLeavesPerPlant = 1600;
    /// <summary>Parts of a plant that dice are thrown for.</summary>
    private enum Part { Trunk = 1, Root, Branch, Leaf, Vine, Bloom }

    private readonly PlantDesignPrototype _design;
    private readonly PlantPiece _leaf, _petal;
    private readonly GrownPlant _plant = new();
    private readonly List<Vector3> _anchors = [];

    private PlantGrower(PlantDesignPrototype design, PlantPiece? leaf, PlantPiece? petal) =>
        (_design, _leaf, _petal) = (
            design,
            leaf ?? PlantPiece.ForShape(design.Leaf, design.Kind is PlantKind.Palm or PlantKind.Flower),
            petal ?? PlantPiece.ForShape(design.Petal, detailed: false));

    /// <param name="leaf">What the leaves are made of. Null: a plain one that the shape is painted on.</param>
    public static GrownPlant Grow(PlantDesignPrototype design, PlantPiece? leaf = null, PlantPiece? petal = null)
    {
        var grower = new PlantGrower(design, leaf, petal);
        switch (design.Kind)
        {
            case PlantKind.Palm: grower.Palm(); break;
            case PlantKind.Tree: grower.Tree(); break;
            case PlantKind.Vine: grower.Vines(); break;
            case PlantKind.Bush: grower.Bush(); break;
            case PlantKind.Flower: grower.Flowers(); break;
            case PlantKind.Cactus: grower.Cactus(); break;
        }
        grower._plant.Shade(design.Kind is PlantKind.Tree or PlantKind.Bush ? 0.5f : 0.75f);
        return grower._plant;
    }

    private Random Dice(Part part, int index = 0) => new(HashCode(_design.Seed, (int)part, index));

    /// <summary>Not <see cref="System.HashCode"/>, which differs each time the game starts.</summary>
    private static int HashCode(int seed, int part, int index)
    {
        uint h = (uint)seed * 2654435761u ^ (uint)part * 2246822519u ^ (uint)index * 3266489917u;
        h = (h ^ h >> 15) * 2246822519u;
        return (int)((h ^ h >> 13) & 0x7FFFFFFF);
    }

    private static float Between(Random dice, float low, float high) => low + (high - low) * dice.NextSingle();
    private static Vector3 Flat(float angle) => new(MathF.Cos(angle), 0f, MathF.Sin(angle));
    private static Vector3 Lean(float heading, float fromUp) => Flat(heading) * MathF.Sin(fromUp) + Vector3.UnitY * MathF.Cos(fromUp);

    private static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-8f ? v / MathF.Sqrt(lenSq) : fallback;
    }

    private static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        from = SafeNormalize(from, Vector3.UnitY);
        to = SafeNormalize(to, Vector3.UnitY);
        float dot = Vector3.Dot(from, to);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f) return Quaternion.CreateFromAxisAngle(PlantMesh.Across(from), MathF.PI);
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1f + dot));
    }

    private float Sway(Vector3 at)
    {
        float up = Math.Clamp(at.Y / MathF.Max(0.1f, _design.Height), 0f, 1f);
        return up * up;
    }

    // ---- Trees and palms --------------------------------------------------------------------------------

    private RootPlan[] PlanRoots()
    {
        int n = Math.Max(0, _design.Roots);
        if (n == 0) return [];
        float r = _design.StemRadius;
        var plans = new RootPlan[n];
        for (int i = 0; i < n; i++)
        {
            var dice = Dice(Part.Root, i);
            float heading = MathF.Tau * (i + Between(dice, -0.22f, 0.22f)) / n;
            float reach = _design.RootReach * r * Between(dice, 0.78f, 1.22f);
            float turn = Between(dice, -0.48f, 0.48f);
            float weight = Between(dice, 0.75f, 1.15f);
            plans[i] = new RootPlan(heading, reach, turn, weight);
        }
        return plans;
    }

    private float TrunkFluteFactor(float y, float theta, RootPlan[] roots, float gnarlPhase, out float valleyAo)
    {
        float hNorm = Math.Clamp(y / MathF.Max(0.25f, _design.Height), 0f, 1f);
        float flute = 0f;
        // Buttress flutes rising seamlessly from each root heading up the lower ~45% of the trunk
        if (roots.Length > 0 && hNorm < 0.55f)
        {
            float heightMask = MathF.Exp(-hNorm * 6.5f) * (1f - MathF.Pow(hNorm / 0.55f, 3f));
            float maxLobe = 0f;
            float valleySum = 0f;
            for (int i = 0; i < roots.Length; i++)
            {
                float d = MathF.Abs(MathF.IEEERemainder(theta - roots[i].Heading, MathF.Tau));
                float w = MathF.Max(0.28f, MathF.PI / MathF.Max(3, roots.Length) * 0.85f);
                float lobe = MathF.Exp(-(d * d) / (2f * w * w * 0.55f)) * roots[i].Weight;
                if (lobe > maxLobe) maxLobe = lobe;
                valleySum += lobe;
            }
            flute += (maxLobe * 0.44f - 0.09f) * heightMask;
            valleyAo = 1f - Math.Clamp((0.62f - MathF.Min(0.62f, valleySum * 0.48f)) * heightMask * 0.52f, 0f, 0.34f);
        }
        else
        {
            valleyAo = 1f;
        }

        // Subtle organic gnarl & bark swell (keeps silhouette non-cylindrical without breaking palm smoothness)
        float gnarlAmp = _design.Kind == PlantKind.Palm ? 0.025f : (0.045f + 0.04f * _design.Crook);
        float swell = MathF.Sin(theta * 3f + hNorm * 5.2f + gnarlPhase) * 0.55f
                    + MathF.Sin(theta * 5f - hNorm * 8.5f + gnarlPhase * 1.7f) * 0.30f
                    + MathF.Sin(hNorm * 14f + gnarlPhase * 0.6f) * 0.15f;
        return MathF.Max(0.76f, 1f + flute + swell * gnarlAmp);
    }

    private (Vector3[] Line, float[] Radii, RootPlan[] Roots, float GnarlPhase) Trunk(float flare, float top)
    {
        const int Points = 18;
        var roots = PlanRoots();
        var dice = Dice(Part.Trunk);
        var (way, wave) = (Flat(dice.NextSingle() * MathF.Tau), dice.NextSingle() * MathF.Tau);
        float gnarlPhase = dice.NextSingle() * MathF.Tau;
        var aside = Vector3.Cross(Vector3.UnitY, way);
        var (line, radii) = (new Vector3[Points], new float[Points]);
        for (int i = 0; i < Points; i++)
        {
            // Closer together at the foot, where the trunk flares into the root buttresses.
            float s = MathF.Pow(i / (Points - 1f), 1.45f), crook = _design.Crook * _design.StemRadius * 2f * s;
            line[i] = Vector3.UnitY * (_design.Height * s) + way * (_design.Bend * _design.Height * s * s + crook * MathF.Sin(s * 7f + wave)) + aside * (crook * MathF.Sin(s * 9f + wave * 2f));
            radii[i] = _design.StemRadius * (1f - (1f - top) * s + flare * MathF.Exp(-s * 11f));
        }
        line[0] -= Vector3.UnitY * (_design.StemRadius * 0.85f);

        float aroundTiles = MathF.Max(2f, MathF.Round(MathF.Max(1.5f, _design.StemRadius * 4.2f)));
        _plant.Stems.Tube(line, radii, StemSides, aroundTiles, Sway, deform: (frac, _, center, radialOut, basePos) =>
        {
            float theta = MathF.Atan2(radialOut.Z, radialOut.X);
            float scale = TrunkFluteFactor(center.Y, theta, roots, gnarlPhase, out float fluteAo);
            var dir = basePos - center;
            var pos = center + dir * scale;
            // Gentle soil-contact AO at very bottom of trunk
            float groundAo = Math.Clamp(0.68f + 0.32f * Math.Clamp(pos.Y / MathF.Max(0.35f, _design.StemRadius * 1.4f), 0f, 1f), 0.65f, 1f);
            return (pos, fluteAo * groundAo, Vector3.Zero, 0f);
        });
        _plant.StemCount++;
        RecordBoneChain(line, Vector3.Zero, 0f, 0f, depth: 0);
        return (line, radii, roots, gnarlPhase);
    }

    private void RecordBoneChain(Vector3[] line, Vector3 pivot, float flex, float phase, byte depth)
    {
        if (line.Length < 2) return;
        int stride = line.Length > 6 ? 2 : 1;
        Vector3 prev = line[0];
        for (int i = stride; i < line.Length; i += stride)
        {
            _plant.Bones.Add(new PlantWindBone(prev, line[i], pivot, flex, phase, depth));
            prev = line[i];
        }
        if (prev != line[^1])
            _plant.Bones.Add(new PlantWindBone(prev, line[^1], pivot, flex, phase, depth));
    }

    private void Palm()
    {
        var (line, radii, roots, gnarlPhase) = Trunk(0.45f, 0.65f);
        RootsOf(line, radii, roots, gnarlPhase);
        var (top, axis) = (line[^1], PlantMesh.Direction(line, line.Length - 1));
        var lean = FromToRotation(Vector3.UnitY, axis);
        int count = Math.Clamp(_design.Leaves, 0, MaxLeavesPerPlant);
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Leaf, i);
            // The youngest stand up in the middle and the oldest hang down.
            float age = (i + 0.5f) / count, heading = i * GoldenAngle + Between(dice, -0.2f, 0.2f);
            var along = SafeNormalize(Vector3.Transform(Lean(heading, (12f + 88f * MathF.Pow(age, 0.8f)) * Degrees), lean), Vector3.UnitY);
            float phase = (i * 0.618034f) % 1f;
            Leaf(top + along * radii[^1] * 0.5f, along, Between(dice, 0.85f, 1.1f) * (0.72f + 0.28f * MathF.Sin(age * MathF.PI)), Between(dice, 0.8f, 1.2f) * (0.6f + 0.6f * age), dice, pivot: top, branchFlex: 0.65f, phase: phase);
            if (i % 2 == 0) _anchors.Add(top + along * (_design.LeafLength * 0.18f));
        }
        BloomsAt([.. Enumerable.Range(0, Math.Max(1, _design.Blooms)).Select(i => (top, SafeNormalize(Vector3.Transform(Lean(i * GoldenAngle + 1f, 75f * Degrees), lean), Vector3.UnitX), top, 0.35f, (i * 0.37f) % 1f))], _design.LeafLength * 0.12f);
        VinesOn(line, radii);
    }

    private void Tree()
    {
        var (line, radii, roots, gnarlPhase) = Trunk(0.70f, 0.34f);
        RootsOf(line, radii, roots, gnarlPhase);
        var ends = new List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)>();
        int count = Math.Max(0, _design.Branches);
        // Conifers (low BranchStart < 0.38) taper branch length conically toward the crown spire!
        bool conical = _design.BranchStart < 0.38f && count >= 5;
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Branch, i);
            float frac = count == 1 ? 1f : i / (count - 1f);
            float s = count == 1 ? 1f : _design.BranchStart + (1f - _design.BranchStart) * frac;
            var (from, radius) = On(line, radii, s * 0.98f);
            // The higher ones stand up more, which makes the crown round (or a crisp conifer spire when conical).
            float fromUp = _design.BranchAngle * Degrees * Between(dice, 0.85f, 1.15f) * (conical ? (1.05f - 0.58f * frac) : (1.1f - 0.45f * frac));
            float lenScale = conical ? (1.10f - 0.82f * MathF.Pow(frac, 0.85f)) : 1f;
            float heading = i * GoldenAngle + Between(dice, -0.3f, 0.3f);
            var dir = Lean(heading, fromUp);
            float phase = (i * 0.618034f) % 1f;
            Branch(from, dir, _design.BranchLength * lenScale * Between(dice, 0.82f, 1.15f), radius * (conical ? 0.42f : 0.62f), _design.Splits, ends, dice, from, 0.55f, phase, parentSurfaceNormal: Flat(heading), isPrimary: true);
        }
        if (count == 0) ends.Add((line[^1], Vector3.UnitY, line[^1], 0.2f, 0f));
        // Enforce leaf budget gracefully across extreme branch/split combos (scales per-end leaf count smoothly instead of exploding to 600k+ tris).
        int perEnd = ends.Count > 0 ? Math.Min(Math.Max(0, _design.Leaves), Math.Max(1, MaxLeavesPerPlant / ends.Count)) : 0;
        int leaf = 0;
        foreach (var (at, way, pivot, flex, phase) in ends) Clump(at, way, perEnd, ref leaf, pivot, flex, phase);
        BloomsAt(ends, _design.LeafLength * 0.7f);
        VinesOn(line, radii);
    }

    private void Branch(Vector3 from, Vector3 way, float length, float radius, int splits, List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)> ends, Random dice, Vector3 rootPivot, float flex, float phase, Vector3 parentSurfaceNormal = default, bool isPrimary = false)
    {
        const int Points = 8;
        var (line, radii) = (new Vector3[Points], new float[Points]);
        float crook = _design.Crook;
        var (at, heading) = (from, way);
        for (int i = 0; i < Points; i++)
        {
            float frac = i / (Points - 1f);
            // Subtle organic branch-collar swell at the base (i == 0) so limbs weld cleanly into the parent stem
            float collar = isPrimary ? 1f + 0.26f * MathF.Exp(-frac * 9f) : 1f + 0.14f * MathF.Exp(-frac * 9f);
            (line[i], radii[i]) = (at, MathF.Max(0.006f, radius * (1f - 0.62f * frac) * collar));
            heading = SafeNormalize(heading + new Vector3(Between(dice, -crook, crook), 0.1f + Between(dice, -crook, crook) * 0.5f, Between(dice, -crook, crook)), heading);
            at += heading * (length / (Points - 1));
        }
        int sides = isPrimary ? PrimaryBranchSides : ThinSides;
        PlantMesh.TubeDeformer? collarDeform = parentSurfaceNormal.LengthSquared() > 1e-4f
            ? (frac, _, _, _, pos) =>
            {
                // Floater normal transfer at the branch-trunk crotch so lighting transitions seamlessly with zero dark crease
                float nBlend = Smoothstep(0.24f, 0f, frac) * 0.72f;
                float ao = 1f - Smoothstep(0.20f, 0f, frac) * 0.18f;
                return (pos, ao, parentSurfaceNormal, nBlend);
            }
            : null;
        _plant.Stems.Tube(line, radii, sides, isPrimary ? 1.5f : 1f, Sway, rootPivot, flex, phase, collarDeform);
        _plant.StemCount++;
        RecordBoneChain(line, rootPivot, flex, phase, isPrimary ? (byte)1 : (byte)2);
        _anchors.Add(line[Points / 2]);
        _anchors.Add(line[^2]);
        ends.Add((line[^1], heading, rootPivot, MathF.Min(1f, flex + 0.18f), phase));
        if (splits <= 0) return;
        float turn = dice.NextSingle() * MathF.Tau;
        for (int i = 0; i < 2; i++)
        {
            int on = 3 + i;
            var (along, side) = (PlantMesh.Direction(line, on), Vector3.Zero);
            var (sin, cos) = MathF.SinCos(turn + i * MathF.PI + Between(dice, -0.4f, 0.4f));
            side = PlantMesh.Across(along);
            side = side * cos + Vector3.Cross(along, side) * sin;
            Branch(line[on], SafeNormalize(along + side * 0.9f, along), length * 0.62f, radii[on] * 0.75f, splits - 1, ends, dice, rootPivot, MathF.Min(1f, flex + 0.15f), (phase + 0.17f * (i + 1)) % 1f, parentSurfaceNormal: side, isPrimary: false);
        }
    }

    private void RootsOf(Vector3[] trunk, float[] trunkRadii, RootPlan[] roots, float gnarlPhase)
    {
        if (roots.Length == 0 || trunk.Length < 2) return;
        float r = _design.StemRadius;
        float trunkTopY = MathF.Max(0.25f, trunk[^1].Y);

        for (int i = 0; i < roots.Length; i++)
        {
            var plan = roots[i];
            const int Points = 11;
            var (line, radii) = (new Vector3[Points], new float[Points]);
            for (int k = 0; k < Points; k++)
            {
                float s = k / (Points - 1f);
                // Start cleanly against the fluted lower trunk (~2.3*r high), sweep smoothly out into an organic buttress arch, then dive cleanly beneath soil (y = -0.18*r)
                float high = 2.35f * r * MathF.Pow(1f - s, 2.35f) + 0.10f * r * (1f - s) - 0.28f * r * s * s * s;
                float hShare = Math.Clamp(high / trunkTopY, 0f, 0.5f);
                var (tCenter, tRad) = On(trunk, trunkRadii, hShare);
                float ang = plan.Heading + plan.Turn * s * s;
                float flute = TrunkFluteFactor(high, ang, roots, gnarlPhase, out _);
                float trunkSurfaceR = tRad * flute;

                // At s = 0, sit right at the trunk's fluted bark surface; flare outward along reach as s grows
                float outward = float.Lerp(trunkSurfaceR * 0.88f, trunkSurfaceR * 0.72f + plan.Reach, MathF.Pow(s, 0.92f));
                var centerXZ = new Vector3(tCenter.X, 0f, tCenter.Z);
                line[k] = centerXZ + Flat(ang) * outward + Vector3.UnitY * high;

                // Buttress tapers smoothly from thick flared ridge into a fine buried root tip
                radii[k] = r * (0.58f * MathF.Pow(1f - s * 0.82f, 0.85f) + 0.05f);
            }

            float rootTile = MathF.Max(1.2f, _design.StemRadius * 2.4f);
            _plant.Stems.Tube(line, radii, RootSides, rootTile, _ => 0f, deform: (frac, _, center, radialOut, basePos) =>
            {
                // Evaluate the trunk's exact fluted surface at this vertex's height for 3D floater shrinkwrap + normal transfer!
                float hShare = Math.Clamp(basePos.Y / trunkTopY, 0f, 0.6f);
                var (tCenter, tRad) = On(trunk, trunkRadii, hShare);
                var fromTrunk = new Vector3(basePos.X - tCenter.X, 0f, basePos.Z - tCenter.Z);
                float distFromTrunk = fromTrunk.Length();
                var trunkN = distFromTrunk > 1e-5f ? fromTrunk / distFromTrunk : Flat(plan.Heading);
                float vTheta = MathF.Atan2(trunkN.Z, trunkN.X);
                float trunkSurfR = tRad * TrunkFluteFactor(basePos.Y, vTheta, roots, gnarlPhase, out _);

                // Real-world buttress fin shape (like Ceiba / mature Oak photos): tall narrow web near the trunk,
                // smoothly broadening into a low rounded surface root as it travels across the soil!
                float finFactor = Smoothstep(0.62f, 0.05f, frac);
                var pos = basePos;
                if (finFactor > 1e-4f)
                {
                    var rel = pos - center;
                    var tangent = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, trunkN));
                    float lateral = Vector3.Dot(rel, tangent);
                    float vert = rel.Y;
                    // Narrow laterally (0.58x) and stretch vertically upward (+0.55x) to form a concave swept buttress wall!
                    pos -= tangent * (lateral * 0.42f * finFactor);
                    pos.Y += MathF.Max(0f, vert) * 0.62f * finFactor;
                }

                // 1. TOP END SHRINKWRAP + FLOATER NORMAL TRANSFER (frac = 0..0.44):
                //    Pulls the root's upper open end flush onto the trunk's bark surface and transfers the trunk's smooth
                //    outward normal so the buttress fin melts seamlessly into the fluted trunk with ZERO seam!
                float topShrink = Smoothstep(0.38f, 0f, frac);
                float topNormBlend = Smoothstep(0.48f, 0f, frac);

                if (topShrink > 1e-4f)
                {
                    // Project onto trunk surface with a tiny 3 mm negative tuck right at frac == 0 so no open cap ever peeks out
                    float targetR = trunkSurfR + float.Lerp(0.004f, -0.004f, topShrink * topShrink);
                    var snappedXZ = new Vector3(tCenter.X, pos.Y, tCenter.Z) + trunkN * targetR;
                    pos = Vector3.Lerp(pos, snappedXZ, topShrink * topShrink);
                }

                // 2. BOTTOM GROUND-ENTRY SHRINKWRAP (frac = 0.70..1.0):
                //    Gently flattens the root vertically and tucks the open tip below y = 0 with upward-blended normals
                float botShrink = Smoothstep(0.70f, 1f, frac);
                var targetNorm = trunkN;
                float normBlend = topNormBlend;

                if (botShrink > 1e-4f)
                {
                    float squash = 1f - 0.55f * botShrink * botShrink;
                    pos.Y = center.Y + (pos.Y - center.Y) * squash - 0.06f * r * botShrink * botShrink;
                    if (botShrink > topNormBlend)
                    {
                        targetNorm = SafeNormalize(Vector3.Lerp(radialOut, Vector3.UnitY, 0.65f), Vector3.UnitY);
                        normBlend = botShrink * 0.65f;
                    }
                }

                // Subtle crevice AO where the root emerges from the trunk and where it meets the soil
                float soilAo = Math.Clamp(0.66f + 0.34f * Math.Clamp(pos.Y / MathF.Max(0.25f, r * 0.9f), 0f, 1f), 0.62f, 1f);
                float junctionAo = 1f - 0.14f * topShrink * (1f - Math.Clamp(Vector3.Dot(radialOut, trunkN), 0f, 1f));
                return (pos, soilAo * junctionAo, targetNorm, normBlend);
            });
            _plant.StemCount++;
        }
    }

    private static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static (Vector3 At, float Radius) On(Vector3[] line, float[] radii, float share)
    {
        // By height, since the points aren't evenly apart.
        float high = line[^1].Y * share;
        int i = 0;
        while (i < line.Length - 2 && line[i + 1].Y < high) i++;
        float s = Math.Clamp((high - line[i].Y) / MathF.Max(1e-4f, line[i + 1].Y - line[i].Y), 0f, 1f);
        return (Vector3.Lerp(line[i], line[i + 1], s), radii[i] + (radii[i + 1] - radii[i]) * s);
    }

    // ---- Vines ------------------------------------------------------------------------------------------

    private void VinesOn(Vector3[] trunk, float[] radii)
    {
        float thick = MathF.Max(0.012f, _design.StemRadius * 0.11f), leaf = MathF.Min(1f, 0.22f / MathF.Max(0.05f, _design.LeafLength));
        for (int i = 0; i < _design.WrappingVines; i++)
        {
            var dice = Dice(Part.Vine, i);
            const int Points = 48;
            float turns = Between(dice, 2f, 3.5f) * (dice.Next(2) == 0 ? 1f : -1f), first = dice.NextSingle() * MathF.Tau, top = Between(dice, 0.65f, 0.92f);
            var line = new Vector3[Points];
            for (int k = 0; k < Points; k++)
            {
                float s = k / (Points - 1f);
                var (at, radius) = On(trunk, radii, s * top);
                line[k] = at + Flat(first + turns * MathF.Tau * s) * (radius + thick * 0.5f);
            }
            Vine(line, thick, _plant.Vines, leaf, 9, dice);
        }
        for (int i = 0; i < _design.HangingVines && _anchors.Count > 0; i++)
        {
            var dice = Dice(Part.Vine, 1000 + i);
            var from = _anchors[dice.Next(_anchors.Count)];
            const int Points = 16;
            float length = MathF.Min(from.Y - 0.3f, _design.Height * Between(dice, 0.3f, 0.75f)), wave = dice.NextSingle() * MathF.Tau;
            if (length < 0.3f) continue;
            var (way, line) = (Flat(wave), new Vector3[Points]);
            for (int k = 0; k < Points; k++)
            {
                float s = k / (Points - 1f), curl = MathF.Max(0f, s - 0.85f) * 6f;
                line[k] = from + Vector3.UnitY * (-length * s + curl * curl * 0.12f) + way * (0.1f * length * MathF.Sin(s * 4f + wave) * s + curl * 0.12f);
            }
            // Hanging vines are anchored at the top branch (`from.Y`) and dangle freely at the bottom tip, so sway increases downward!
            float topSway = Sway(from) * 0.45f;
            float invLen = 1f / MathF.Max(0.1f, length);
            float HangingSway(Vector3 pt)
            {
                float drop = Math.Clamp((from.Y - pt.Y) * invLen, 0f, 1f);
                return topSway + (1f - topSway) * drop * drop;
            }
            Vine(line, thick, _plant.Vines, leaf, 7, dice, HangingSway, pivot: from, branchFlex: 0.95f, phase: (i * 0.43f) % 1f);
        }
    }

    /// <summary>A long thin stem with leaves on it.</summary>
    private void Vine(Vector3[] line, float thick, PlantMesh mesh, float leafSize, int leaves, Random dice, Func<Vector3, float>? swayFn = null, Vector3 pivot = default, float branchFlex = 0f, float phase = 0f)
    {
        var fn = swayFn ?? Sway;
        mesh.Tube(line, [.. line.Select((_, i) => thick * (1f - 0.65f * i / (line.Length - 1f)))], ThinSides, 1f, fn, pivot, branchFlex, phase);
        _plant.StemCount++;
        LeavesAlong(line, 0.1f, 0.95f, leaves, leafSize, dice, fn, pivot, branchFlex, phase);
    }

    private void Vines()
    {
        int count = Math.Max(1, _design.Stems);
        var tips = new List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)>();
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Vine, i);
            const int Points = 36;
            float heading = i * GoldenAngle + Between(dice, -0.4f, 0.4f), size = Between(dice, 0.65f, 1.1f);
            float turned = (90f - _design.Spread * Between(dice, 0.5f, 1.2f)) * Degrees, step = _design.Height * size * 1.35f / Points, wave = dice.NextSingle() * MathF.Tau;
            var (out_, aside) = (Flat(heading), Vector3.Cross(Flat(heading), Vector3.UnitY));
            float way = dice.Next(3) == 0 ? 1f : -1f;
            var at = Flat(heading) * (_design.StemRadius * 2.5f * MathF.Sqrt(i)) - Vector3.UnitY * 0.05f;
            var line = new Vector3[Points];
            for (int k = 0; k < Points; k++)
            {
                float s = k / (Points - 1f), curl = MathF.Max(0f, (s - 0.5f) * 2f);
                line[k] = at;
                // It wanders at first, then turns ever tighter.
                turned += (_design.Crook * 2.2f * MathF.Cos(s * 11f + wave) * (1f - curl) + way * _design.Curl * MathF.Tau * 2f * curl * 2f) / Points;
                float stride = step * (1f - 0.72f * curl);
                at += (out_ * MathF.Cos(turned) + Vector3.UnitY * MathF.Sin(turned)) * stride + aside * (stride * (0.35f * MathF.Sin(s * 5f + wave) * (1f - curl) + 0.16f * curl));
                if (at.Y < _design.StemRadius && k > 2) at.Y = _design.StemRadius;
            }
            float phase = (i * 0.618034f) % 1f;
            Vine(line, _design.StemRadius, _plant.Stems, 1f, _design.Leaves, dice, pivot: line[0], branchFlex: 0.70f, phase: phase);
            tips.Add((line[Points * 2 / 5], SafeNormalize(aside * way + Vector3.UnitY * 0.8f + out_ * 0.4f, Vector3.UnitY), line[0], 0.55f, phase));
            tips.Add((line[Points / 5], SafeNormalize(-aside * way + Vector3.UnitY * 0.8f + out_ * 0.3f, Vector3.UnitY), line[0], 0.40f, phase));
        }
        // Blooms stand on short stalks of their own.
        BloomsAt([.. tips.Where((_, i) => i % 2 == 0), .. tips.Where((_, i) => i % 2 == 1)], _design.BloomSize * 1.2f);
    }

    // ---- Bushes and flowers -----------------------------------------------------------------------------

    private Vector3[] Shoot(int i, int count, Random dice)
    {
        const int Points = 9;
        float heading = i * GoldenAngle + Between(dice, -0.3f, 0.3f), out_ = count == 1 ? 0f : MathF.Sqrt((i + 0.5f) / count);
        float lean = _design.Spread * Degrees * out_, length = _design.Height * (1f - 0.25f * out_) * Between(dice, 0.8f, 1.1f);
        var line = new Vector3[Points];
        var at = Flat(heading) * (_design.StemRadius * 3f * out_) - Vector3.UnitY * 0.03f;
        float crook = _design.Crook * 0.5f;
        for (int k = 0; k < Points; k++)
        {
            line[k] = at;
            float s = k / (Points - 1f);
            heading += Between(dice, -crook, crook);
            at += Lean(heading, lean + _design.Bend * 1.6f * s) * (length / (Points - 1));
        }
        return line;
    }

    private void Bush()
    {
        int count = Math.Max(1, _design.Stems);
        var tips = new List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)>();
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Trunk, i);
            var line = Shoot(i, count, dice);
            float phase = (i * 0.618034f) % 1f;
            _plant.Stems.Tube(line, [.. line.Select((_, k) => _design.StemRadius * (1f - 0.08f * k))], TwigSides, 1f, Sway, line[0], 0.72f, phase);
            _plant.StemCount++;
            LeavesAlong(line, 0.22f, 1f, _design.Leaves, 1f, Dice(Part.Leaf, i), pivot: line[0], branchFlex: 0.72f, phase: phase);
            tips.Add((line[^1], PlantMesh.Direction(line, line.Length - 1), line[0], 0.72f, phase));
        }
        BloomsAt(tips, _design.LeafLength * 0.45f);
    }

    private void Flowers()
    {
        int count = Math.Max(1, _design.Stems);
        var tips = new List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)>();
        for (int i = 0; i < count; i++)
        {
            var line = Shoot(i, count, Dice(Part.Trunk, i));
            float phase = (i * 0.618034f) % 1f;
            _plant.Stems.Tube(line, [.. line.Select((_, k) => _design.StemRadius * (1f - 0.05f * k))], ThinSides, 1f, Sway, line[0], 0.85f, phase);
            _plant.StemCount++;
            tips.Add((line[^1], PlantMesh.Direction(line, line.Length - 1), line[0], 0.85f, phase));
        }
        // The leaves stand around the foot.
        for (int i = 0; i < _design.Leaves; i++)
        {
            var dice = Dice(Part.Leaf, i);
            var along = Lean(i * GoldenAngle, Between(dice, 25f, 65f) * Degrees);
            Leaf(along * (_design.StemRadius * 2f), along, Between(dice, 0.7f, 1.1f), 1f, dice, pivot: Vector3.Zero, branchFlex: 0.6f, phase: (i * 0.31f) % 1f);
        }
        BloomsAt(tips, 0f);
    }

    // ---- Cacti ------------------------------------------------------------------------------------------

    private const float ArmThickness = 0.62f, RibDepth = 0.16f;

    private void Cactus()
    {
        int count = Math.Max(1, _design.Stems);
        float r = _design.StemRadius;
        var tops = new List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)>();
        var columns = new List<(Vector3[] Line, float Radius)>();
        for (int i = 0; i < count; i++)
        {
            // The ones further out are smaller and lean away.
            var dice = Dice(Part.Trunk, i);
            float out_ = count == 1 ? 0f : MathF.Sqrt(i / (float)count), size = (1f - 0.45f * out_) * Between(dice, 0.9f, 1.1f);
            float heading = i * GoldenAngle + Between(dice, -0.3f, 0.3f), lean = _design.Spread * Degrees * out_;
            const int Points = 9;
            var line = new Vector3[Points];
            var at = Flat(heading) * (r * 1.9f * MathF.Sqrt(i)) - Vector3.UnitY * (r * 0.3f);
            float step = (_design.Height * size + r * 0.3f) / (Points - 1);
            for (int k = 0; k < Points; k++)
            {
                line[k] = at;
                float s = k / (Points - 1f);
                heading += Between(dice, -1f, 1f) * _design.Crook * 0.4f;
                at += Lean(heading, lean * (1f - 0.5f * s) + _design.Bend * s) * step;
            }
            Column(line, r * size, true, tops);
            columns.Add((line, r * size));
        }
        for (int i = 0; i < _design.Branches; i++)
        {
            var dice = Dice(Part.Branch, i);
            var (line, radius) = columns[i % columns.Count];
            float share = Between(dice, _design.BranchStart, MathF.Min(0.85f, _design.BranchStart + 0.3f)) * (line.Length - 1), thick = radius * ArmThickness;
            int on = Math.Min((int)share, line.Length - 2);
            var from = Vector3.Lerp(line[on], line[on + 1], share - on);
            var away = Flat(i * GoldenAngle + Between(dice, -0.4f, 0.4f));
            // Straight out of the trunk, round the elbow and up.
            float elbow = radius + thick * 1.4f, up = _design.BranchLength * Between(dice, 0.65f, 1.15f);
            const int Turn = 6, Rise = 5;
            var arm = new Vector3[Turn + Rise + 1];
            arm[0] = from + away * (radius * 0.5f);
            for (int k = 0; k < Turn; k++)
            {
                var (sin, cos) = MathF.SinCos(MathF.PI * 0.5f * k / (Turn - 1f));
                arm[1 + k] = from + away * (radius + elbow * sin) + Vector3.UnitY * (elbow * (1f - cos));
            }
            for (int k = 1; k <= Rise; k++)
                arm[Turn + k] = arm[Turn] + (Vector3.UnitY + away * (_design.Crook * 0.25f)) * (up * k / Rise);
            Column(arm, thick, false, tops);
        }
        BloomsAt(tops, 0f);
    }

    /// <summary>A ribbed column with a round top, which <paramref name="line"/> reaches up to.</summary>
    private void Column(Vector3[] line, float radius, bool foot, List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)> tops)
    {
        const int Dome = 6;
        var way = SafeNormalize(line[^1] - line[^2], Vector3.UnitY);
        float length = 0f;
        for (int k = 1; k < line.Length; k++) length += (line[k] - line[k - 1]).Length();
        // A low one is a ball: its dome goes down to half its height.
        float dome = MathF.Min(radius * 1.15f, length * 0.5f), walked = 0f;
        var (points, radii) = (new List<Vector3>(), new List<float>());
        for (int k = 0; k < line.Length; k++)
        {
            if (k > 0) walked += (line[k] - line[k - 1]).Length();
            if (walked > length - dome) break;
            points.Add(line[k]);
            radii.Add(radius * (foot ? 0.82f + 0.18f * Smoothstep(0f, 0.3f, walked / length) : 1f));
        }
        for (int k = 0; k < Dome; k++)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI * 0.5f * (k + 0.5f) / Dome);
            points.Add(line[^1] - way * (dome * (1f - sin)));
            radii.Add(radius * cos);
        }
        int ribs = Math.Max(3, _design.Ribs);
        // Two sides to a rib, so that every other corner is the edge of one. The texture goes around once for each.
        _plant.Stems.Tube(points, radii, ribs * 2, ribs, _ => 0f, deform: (_, angle, center, _, pos) =>
        {
            bool edge = (int)MathF.Round(angle * ribs / MathF.PI) % 2 == 0;
            return (edge ? pos : center + (pos - center) * (1f - RibDepth), edge ? 1f : 0.6f, Vector3.Zero, 0f);
        });
        _plant.StemCount++;
        tops.Add((line[^1], way, default, 0f, 0f));
    }

    // ---- Leaves and blooms ------------------------------------------------------------------------------

    private void Leaf(Vector3 foot, Vector3 along, float size, float droop, Random dice, Func<Vector3, float>? swayFn = null, Vector3 pivot = default, float branchFlex = 0f, float phase = 0f)
    {
        if (_plant.LeafCount >= MaxLeavesPerPlant) return;
        along = SafeNormalize(along, Vector3.UnitY);
        // The upper side is up, whichever way the leaf points, with a little roll.
        var side = Vector3.Cross(along, Vector3.UnitY);
        side = side.LengthSquared() > 1e-4f ? Vector3.Normalize(side) : Flat(dice.NextSingle() * MathF.Tau);
        var face = Vector3.Cross(side, along);
        face = SafeNormalize(face + side * Between(dice, -0.3f, 0.3f), Vector3.UnitY);
        float sway = (swayFn ?? Sway)(foot);
        _plant.Leaves.Stick(_leaf, foot, along, face, _design.LeafLength * size, _design.LeafWidth * size, _design.Droop * droop * Degrees, _design.Fold, sway, 1f, pivot, branchFlex, phase);
        _plant.LeafCount++;
    }

    /// <summary>A ball of leaves around the end of a branch.</summary>
    private void Clump(Vector3 at, Vector3 way, int count, ref int index, Vector3 pivot, float branchFlex, float phase)
    {
        for (int i = 0; i < count; i++)
        {
            var dice = Dice(Part.Leaf, index++);
            float up = 1f - 1.5f * (i + 0.5f) / Math.Max(1, count), flat = MathF.Sqrt(MathF.Max(0f, 1f - up * up));
            var out_ = SafeNormalize(Flat(i * GoldenAngle + Between(dice, -0.4f, 0.4f)) * flat + Vector3.UnitY * up + way * 0.35f, way);
            Leaf(at - way * (_design.LeafLength * 0.5f * dice.NextSingle()), out_, Between(dice, 0.75f, 1.15f), Between(dice, 0.7f, 1.3f), dice, pivot: pivot, branchFlex: branchFlex, phase: phase);
        }
    }

    private void LeavesAlong(Vector3[] line, float from, float to, int count, float size, Random dice, Func<Vector3, float>? swayFn = null, Vector3 pivot = default, float branchFlex = 0f, float phase = 0f)
    {
        for (int i = 0; i < count; i++)
        {
            float frac = from + (to - from) * (i + 0.5f) / count;
            float s = frac * (line.Length - 1);
            int k = Math.Min((int)s, line.Length - 2);
            var (at, along) = (Vector3.Lerp(line[k], line[k + 1], s - k), PlantMesh.Direction(line, k));
            var side = PlantMesh.Across(along);
            var (sin, cos) = MathF.SinCos(i * GoldenAngle + Between(dice, -0.4f, 0.4f));
            side = side * cos + Vector3.Cross(along, side) * sin;
            Leaf(at, SafeNormalize(side + along * 0.55f, along), size * Between(dice, 0.75f, 1.1f), Between(dice, 0.7f, 1.2f), dice, swayFn, pivot, branchFlex * frac * frac, phase);
        }
    }

    /// <summary>Puts as many blooms as the design has on the places, each on a stalk.</summary>
    private void BloomsAt(List<(Vector3 At, Vector3 Way, Vector3 Pivot, float Flex, float Phase)> places, float stalk)
    {
        if (places.Count == 0) return;
        for (int i = 0; i < _design.Blooms; i++)
        {
            var dice = Dice(Part.Bloom, i);
            var (at, way, pivot, flex, phase) = places[i * Math.Max(1, places.Count / Math.Max(1, _design.Blooms)) % places.Count];
            // A second one on the same place goes another way.
            if (i >= places.Count) way = SafeNormalize(way + Flat(dice.NextSingle() * MathF.Tau) * 0.9f, Vector3.UnitY);
            if (stalk > 0f)
            {
                var end = at + way * stalk;
                float thick = MathF.Max(0.004f, MathF.Min(_design.StemRadius, _design.BloomSize * 0.1f));
                _plant.Vines.Tube([at, Vector3.Lerp(at, end, 0.5f) + Vector3.UnitY * stalk * 0.08f, end], [thick, thick * 0.9f, thick * 0.8f], ThinSides, 1f, Sway, pivot, flex, phase);
                at = end;
            }
            Bloom(at, way, _design.BloomSize * Between(dice, 0.8f, 1.1f), dice.NextSingle() * MathF.Tau, pivot, flex, phase);
        }
    }

    private void Bloom(Vector3 at, Vector3 way, float size, float turn, Vector3 pivot, float branchFlex, float phase)
    {
        float open = _design.Open * Degrees, sway = Sway(at);
        var side = PlantMesh.Across(way);
        var other = Vector3.Cross(way, side);
        for (int i = 0; i < _design.Petals; i++)
        {
            var (sin, cos) = MathF.SinCos(turn + MathF.Tau * i / _design.Petals);
            var (so, co) = MathF.SinCos(open * (i % 2 == 0 ? 1f : 0.85f));
            var out_ = side * cos + other * sin;
            // The upper side of a petal looks into the bloom, and the tips turn outward.
            _plant.Petals.Stick(_petal, at, way * co + out_ * so, way * so - out_ * co, size, size * _design.PetalWidth, open * 0.7f, 0.25f, sway, 0.3f, pivot, branchFlex, phase);
        }
        _plant.Cores.Ball(at + way * (size * 0.1f), size * _design.CoreSize * 0.5f, sway, pivot, branchFlex, phase);
        _plant.BloomCount++;
    }
}
