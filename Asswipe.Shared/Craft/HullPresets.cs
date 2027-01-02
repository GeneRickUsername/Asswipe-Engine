using System.Numerics;

namespace Asswipe.Shared.Craft;

/// <summary>
/// Parametric Sprocket-style hull presets built on <see cref="HullCage"/>: flat/sloped armor plates, smooth or hard-chined
/// plane fuselages, V-hull boats with pinched bows, welded M4A3 &amp; cast M4A1 Sherman tank hulls/turrets, and hollow
/// closed-loop space station rings.
/// </summary>
public static class HullPresets
{
    /// <summary>Single flat or sloped 4-corner thickened armor plate in the XZ/XY plane.</summary>
    public static HullCage CreateArmorPlate(float width = 2.0f, float height = 1.2f, float thicknessMm = 45f,
        HullMaterialKind material = HullMaterialKind.RolledHomogeneousArmor)
    {
        var cage = new HullCage { SubdivisionLevel = 0 };
        float hw = width * 0.5f, hh = height * 0.5f;
        int v0 = cage.AddVertex(new Vector3(-hw, -hh, 0f));
        int v1 = cage.AddVertex(new Vector3( hw, -hh, 0f));
        int v2 = cage.AddVertex(new Vector3( hw,  hh, 0f));
        int v3 = cage.AddVertex(new Vector3(-hw,  hh, 0f));
        cage.AddFace([v0, v1, v2, v3], thicknessMm, material, HullSectorKind.Solid);
        cage.SetAllEdgeCreases(1f);
        return cage;
    }

    /// <summary>
    /// Smooth cylindrical or hard-chined plane/shuttle fuselage built from lofted cross-section rings with a real hollow cabin,
    /// optional canopy glass/open cockpit sector, and rear hatch/ramp opening.
    /// </summary>
    public static HullCage CreatePlaneFuselage(
        float length = 9.0f,
        float width = 2.2f,
        float height = 1.9f,
        bool smooth = true,
        bool canopyGlass = true)
    {
        int sides = smooth ? 8 : 6;
        // Stations from tail (-Z) to nose (+Z): (zNorm, widthScale, topScale, botScale, yOffset)
        (float z, float w, float top, float bot, float yOff)[] stations =
        [
            (-0.50f, 0.30f, 0.35f, 0.25f,  0.15f),
            (-0.20f, 0.92f, 0.95f, 0.85f,  0.00f),
            ( 0.12f, 1.00f, 1.00f, 0.90f,  0.00f),
            ( 0.34f, 0.82f, 0.78f, 0.75f, -0.05f),
            ( 0.50f, 0.22f, 0.24f, 0.20f, -0.15f)
        ];

        var cage = BuildLoftedRings(stations, length, width * 0.5f, height * 0.5f, sides,
            thicknessMm: 14f, material: HullMaterialKind.AluminumAlloy,
            crease: smooth ? 0.0f : 1.0f, capFront: true, capRear: false, closedLoop: false);
        cage.SubdivisionLevel = smooth ? 1 : 0;

        // Top forward cockpit sector -> refractive canopy glass (or open cockpit)
        int cockpitRing = 2; // between station 2 and 3
        for (int i = 0; i < cage.Faces.Count; i++)
        {
            if (i >= cockpitRing * sides && i < (cockpitRing + 1) * sides)
            {
                // Topmost sector(s)
                int sector = i - cockpitRing * sides;
                if (sector == 0 || sector == sides - 1)
                    cage.Faces[i].Sector = canopyGlass ? HullSectorKind.Glass : HullSectorKind.Open;
            }
        }
        // Rear cargo ramp hatch
        int rearCapStart = (stations.Length - 1) * sides;
        if (rearCapStart < cage.Faces.Count) cage.Faces[rearCapStart].Sector = HullSectorKind.Hatch;
        cage.MarkDirty();
        return cage;
    }

    /// <summary>
    /// V-hull boat / gunboat with creased keel, knife-edge pinched bow, open deck cockpit, solid foredeck, and transom stern.
    /// </summary>
    public static HullCage CreateBoatHull(float length = 8.0f, float beam = 2.8f, float depth = 1.4f, bool hardChine = true, bool openDeck = true)
    {
        var cage = new HullCage { SubdivisionLevel = hardChine ? 0 : 1 };
        // Cross-section profile (6 points per station, CCW looking from +Z to -Z):
        // 0: Keel bottom, 1: Starboard chine, 2: Starboard gunwale, 3: Deck center, 4: Port gunwale, 5: Port chine
        (float z, float wScale, float keelY, float chineY, float gunwaleY)[] stations =
        [
            (-0.50f, 0.85f, -0.45f, -0.10f, 0.50f), // Transom stern
            (-0.15f, 1.00f, -0.50f, -0.12f, 0.52f), // Midship
            ( 0.20f, 0.78f, -0.46f, -0.06f, 0.58f), // Forebody
            ( 0.50f, 0.04f, -0.25f,  0.10f, 0.68f)  // Pinched knife-edge bow
        ];

        float hw = beam * 0.5f;
        int ringVerts = 6;
        for (int s = 0; s < stations.Length; s++)
        {
            var st = stations[s];
            float z = st.z * length;
            float w = hw * st.wScale;
            cage.AddVertex(new Vector3(0f, st.keelY * depth, z));
            cage.AddVertex(new Vector3(-w * 0.82f, st.chineY * depth, z));
            cage.AddVertex(new Vector3(-w, st.gunwaleY * depth, z));
            cage.AddVertex(new Vector3(0f, (st.gunwaleY + 0.06f) * depth, z));
            cage.AddVertex(new Vector3( w, st.gunwaleY * depth, z));
            cage.AddVertex(new Vector3( w * 0.82f, st.chineY * depth, z));
        }

        for (int s = 0; s < stations.Length - 1; s++)
        {
            int b0 = s * ringVerts, b1 = (s + 1) * ringVerts;
            for (int i = 0; i < ringVerts; i++)
            {
                int next = (i + 1) % ringVerts;
                // Deck sectors (2->3 and 3->4): open cockpit aft/mid, closed foredeck near bow!
                bool isDeck = i is 2 or 3;
                var sector = (isDeck && s < 2 && openDeck) ? HullSectorKind.Open : HullSectorKind.Solid;
                cage.AddFace([b0 + i, b1 + i, b1 + next, b0 + next],
                    thicknessMm: isDeck ? 18f : 28f,
                    material: HullMaterialKind.StructuralSteel,
                    sector: sector);
            }
        }

        // Transom stern cap (bottom + sides)
        cage.AddFace([0, 5, 4, 3], 26f, HullMaterialKind.StructuralSteel, HullSectorKind.Solid);
        cage.AddFace([0, 3, 2, 1], 26f, HullMaterialKind.StructuralSteel, HullSectorKind.Solid);

        cage.SetAllEdgeCreases(hardChine ? 1f : 0.15f);
        // Always keep keel line (vertex 0) and gunwale edges crisp!
        for (int s = 0; s < stations.Length - 1; s++)
        {
            cage.SetEdgeCrease(s * ringVerts + 0, (s + 1) * ringVerts + 0, 1f);
            cage.SetEdgeCrease(s * ringVerts + 2, (s + 1) * ringVerts + 2, 1f);
            cage.SetEdgeCrease(s * ringVerts + 4, (s + 1) * ringVerts + 4, 1f);
        }
        cage.MarkDirty();
        return cage;
    }

    /// <summary>
    /// Sherman-style medium tank hull: set <paramref name="castRounded"/> = false for a welded/rolled M4A3 hull (47° sloped glacis
    /// + rounded cast front transmission housing) or true for a smooth organic cast M4A1 hull! Includes hollow interior,
    /// front driver hatch sector, and central roof turret-ring cutout.
    /// </summary>
    public static HullCage CreateShermanHull(float length = 5.8f, float width = 2.62f, float height = 1.55f, bool castRounded = false)
    {
        var cage = new HullCage { SubdivisionLevel = castRounded ? 2 : 1 };
        float hw = width * 0.5f;
        HullMaterialKind mat = castRounded ? HullMaterialKind.CastSteel : HullMaterialKind.RolledHomogeneousArmor;

        // 5 longitudinal stations (rear engine deck -> rear hull -> mid fighting compartment -> glacis top -> transmission nose)
        // Each ring has 6 vertices: 0=BellyL, 1=BellyR, 2=SponsonR, 3=RoofR, 4=RoofL, 5=SponsonL
        (float z, float bw, float sw, float rw, float by, float sy, float ry)[] stations =
        [
            (-0.50f * length, hw * 0.72f, hw * 0.96f, hw * 0.88f, 0.00f, height * 0.42f, height * 0.88f), // Rear plate
            (-0.18f * length, hw * 0.76f, hw * 1.00f, hw * 0.94f, 0.00f, height * 0.45f, height * 1.00f), // Fighting compartment rear
            ( 0.22f * length, hw * 0.76f, hw * 1.00f, hw * 0.94f, 0.00f, height * 0.45f, height * 1.00f), // Glacis top / driver roof
            ( 0.44f * length, hw * 0.72f, hw * 0.92f, hw * 0.84f, 0.04f, height * 0.34f, height * 0.52f), // Sloped 47 deg glacis nose
            ( 0.52f * length, hw * 0.62f, hw * 0.76f, hw * 0.66f, 0.14f, height * 0.28f, height * 0.38f)  // Cast rounded transmission nose
        ];

        int rv = 6;
        for (int s = 0; s < stations.Length; s++)
        {
            var st = stations[s];
            cage.AddVertex(new Vector3( st.bw, st.by, st.z)); // 0 BellyL
            cage.AddVertex(new Vector3(-st.bw, st.by, st.z)); // 1 BellyR
            cage.AddVertex(new Vector3(-st.sw, st.sy, st.z)); // 2 SponsonR
            cage.AddVertex(new Vector3(-st.rw, st.ry, st.z)); // 3 RoofR
            cage.AddVertex(new Vector3( st.rw, st.ry, st.z)); // 4 RoofL
            cage.AddVertex(new Vector3( st.sw, st.sy, st.z)); // 5 SponsonL
        }

        for (int s = 0; s < stations.Length - 1; s++)
        {
            int b0 = s * rv, b1 = (s + 1) * rv;
            for (int i = 0; i < rv; i++)
            {
                int next = (i + 1) % rv;
                // Sector 0 = belly, 1 = lower right, 2 = upper right, 3 = roof/glacis, 4 = upper left, 5 = lower left
                float thick = i switch
                {
                    0 => 25f,
                    3 => s >= 2 ? 63.5f : 22f, // 63.5 mm sloped glacis, 22 mm roof
                    _ => 38f
                };
                HullSectorKind sector = HullSectorKind.Solid;
                if (i == 3 && s == 1) sector = HullSectorKind.TurretRing; // central fighting compartment roof -> turret ring!
                if (i == 3 && s == 0) sector = HullSectorKind.Hatch;      // engine deck / driver access hatch
                cage.AddFace([b0 + i, b1 + i, b1 + next, b0 + next], thick, s == 3 ? HullMaterialKind.CastSteel : mat, sector);
            }
        }

        // Rear cap (38 mm) & front transmission cap (51 mm cast steel)
        int last = (stations.Length - 1) * rv;
        cage.AddFace([0, 5, 4, 3], 38f, mat, HullSectorKind.Solid);
        cage.AddFace([0, 3, 2, 1], 38f, mat, HullSectorKind.Solid);
        cage.AddFace([last + 0, last + 1, last + 2, last + 3], 51f, HullMaterialKind.CastSteel, HullSectorKind.Solid);
        cage.AddFace([last + 0, last + 3, last + 4, last + 5], 51f, HullMaterialKind.CastSteel, HullSectorKind.Solid);

        // Creases: M4A1 cast softens upper shoulders & nose; M4A3 welded stays crisp except the cast lower nose!
        cage.SetAllEdgeCreases(castRounded ? 0.15f : 1.0f);
        // Keep belly floor flat & crisp on both variants
        for (int s = 0; s < stations.Length - 1; s++)
        {
            cage.SetEdgeCrease(s * rv + 0, (s + 1) * rv + 0, 1f);
            cage.SetEdgeCrease(s * rv + 1, (s + 1) * rv + 1, 1f);
        }
        // Always round the front cast transmission housing (last station) on BOTH M4A3 and M4A1!
        for (int i = 0; i < rv; i++)
            cage.SetEdgeCrease(last + i, last + (i + 1) % rv, 0.12f);

        cage.MarkDirty();
        return cage;
    }

    /// <summary>
    /// Cast Sherman-style rounded turret (or hard-faceted modern turret) with hollow interior, bottom turret ring opening,
    /// front <see cref="HullSectorKind.MantletOpening"/> for mounting a real weapon, and top commander cupola hatch!
    /// </summary>
    public static HullCage CreateShermanTurret(float radius = 0.96f, float height = 0.88f, bool castRounded = true)
    {
        int sides = 8;
        var cage = new HullCage { SubdivisionLevel = castRounded ? 2 : 0 };
        HullMaterialKind mat = castRounded ? HullMaterialKind.CastSteel : HullMaterialKind.RolledHomogeneousArmor;

        // 3 horizontal rings bottom-to-top: base turret ring -> wide curved cheeks + bustle -> roof perimeter
        (float y, float rx, float rzFront, float rzBack)[] rings =
        [
            (0.00f,          radius * 0.92f, radius * 0.92f, radius * 0.96f),
            (height * 0.50f, radius * 1.00f, radius * 0.98f, radius * 1.18f), // bustle overhang at rear (-Z)
            (height * 0.95f, radius * 0.78f, radius * 0.76f, radius * 0.95f)
        ];

        for (int r = 0; r < rings.Length; r++)
        {
            var ring = rings[r];
            for (int i = 0; i < sides; i++)
            {
                float ang = (i + 0.5f) / sides * MathF.Tau; // sector 0 straddles +Z (front mantlet!)
                float x = MathF.Sin(ang) * ring.rx;
                float cz = MathF.Cos(ang);
                float z = cz >= 0f ? cz * ring.rzFront : cz * ring.rzBack;
                cage.AddVertex(new Vector3(x, ring.y, z));
            }
        }

        for (int r = 0; r < rings.Length - 1; r++)
        {
            int b0 = r * sides, b1 = (r + 1) * sides;
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                bool isFront = i == 0 || i == sides - 1;
                float thick = isFront ? 76f : 51f; // 76 mm front turret cheeks, 51 mm sides/rear
                HullSectorKind sector = (r == 0 && i == sides - 1) ? HullSectorKind.MantletOpening : HullSectorKind.Solid;
                cage.AddFace([b0 + i, b0 + next, b1 + next, b1 + i], thick, mat, sector);
            }
        }

        // Roof panels with a central commander cupola Hatch sector
        int topBase = (rings.Length - 1) * sides;
        int roofInnerStart = cage.Vertices.Count;
        for (int i = 0; i < sides; i++)
        {
            var outer = cage.Vertices[topBase + i].Position;
            cage.AddVertex(new Vector3(outer.X * 0.48f, height, outer.Z * 0.48f));
        }
        for (int i = 0; i < sides; i++)
        {
            int next = (i + 1) % sides;
            cage.AddFace([topBase + i, topBase + next, roofInnerStart + next, roofInnerStart + i], 25f, mat, HullSectorKind.Solid);
        }
        // Central roof commander cupola hatch opening (2 quads forming the cupola octagon)
        int[] hatchRing = Enumerable.Range(roofInnerStart, sides).ToArray();
        cage.AddFace(hatchRing, 25f, mat, HullSectorKind.Hatch);

        cage.SetAllEdgeCreases(castRounded ? 0.12f : 1.0f);
        // Keep base turret bearing ring crisp so it seats flush on the hull turret ring!
        for (int i = 0; i < sides; i++)
            cage.SetEdgeCrease(i, (i + 1) % sides, 1f);

        cage.MarkDirty();
        return cage;
    }

    /// <summary>
    /// Closed-loop hollow space station / centrifuge ring with flat outer deck floor, smooth or hard-faceted outer armor,
    /// walkable interior corridor, and airlock hatch sectors.
    /// </summary>
    public static HullCage CreateStationRing(float majorRadius = 12f, float corridorWidth = 3.2f, float corridorHeight = 3.0f, int segments = 16, bool smooth = false)
    {
        segments = Math.Max(6, segments);
        int sides = 6;
        var cage = new HullCage { SubdivisionLevel = smooth ? 1 : 0 };
        float hw = corridorWidth * 0.5f, hh = corridorHeight * 0.5f;

        // Cross-section in local (radial, axial) plane: flat floor at outer radius (+radial), arched roof inward (-radial)
        Vector2[] profile =
        [
            new( hh, -hw * 0.85f),
            new( hh,  hw * 0.85f),
            new( 0f,  hw),
            new(-hh,  hw * 0.70f),
            new(-hh, -hw * 0.70f),
            new( 0f, -hw)
        ];

        for (int s = 0; s < segments; s++)
        {
            float ang = s / (float)segments * MathF.Tau;
            Vector3 radial = new(MathF.Cos(ang), 0f, MathF.Sin(ang));
            Vector3 axial = Vector3.UnitY;
            Vector3 center = radial * majorRadius;
            for (int i = 0; i < sides; i++)
                cage.AddVertex(center + radial * profile[i].X + axial * profile[i].Y);
        }

        for (int s = 0; s < segments; s++)
        {
            int b0 = s * sides;
            int b1 = ((s + 1) % segments) * sides;
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                bool isAirlock = (s % (segments / 4) == 0) && i == 3; // inward hub-facing airlock hatch every 90 deg
                bool isWindow = (s % 2 == 1) && i is 2 or 5;          // viewport glass windows on side corridors
                var sector = isAirlock ? HullSectorKind.Hatch : isWindow ? HullSectorKind.Glass : HullSectorKind.Solid;
                cage.AddFace([b0 + i, b1 + i, b1 + next, b0 + next], 40f, HullMaterialKind.CompositeArmor, sector);
            }
        }

        cage.SetAllEdgeCreases(smooth ? 0.15f : 1.0f);
        cage.MarkDirty();
        return cage;
    }

    private static HullCage BuildLoftedRings(
        (float z, float w, float top, float bot, float yOff)[] stations,
        float length, float halfWidth, float halfHeight, int sides,
        float thicknessMm, HullMaterialKind material, float crease,
        bool capFront, bool capRear, bool closedLoop)
    {
        var cage = new HullCage();
        for (int s = 0; s < stations.Length; s++)
        {
            var st = stations[s];
            float z = st.z * length;
            for (int i = 0; i < sides; i++)
            {
                float ang = (i + 0.5f) / sides * MathF.Tau;
                float x = MathF.Sin(ang) * halfWidth * st.w;
                float cy = MathF.Cos(ang);
                float y = st.yOff + cy * halfHeight * (cy >= 0f ? st.top : st.bot);
                cage.AddVertex(new Vector3(x, y, z));
            }
        }

        int spans = closedLoop ? stations.Length : stations.Length - 1;
        for (int s = 0; s < spans; s++)
        {
            int b0 = s * sides;
            int b1 = ((s + 1) % stations.Length) * sides;
            for (int i = 0; i < sides; i++)
            {
                int next = (i + 1) % sides;
                cage.AddFace([b0 + i, b1 + i, b1 + next, b0 + next], thicknessMm, material, HullSectorKind.Solid);
            }
        }

        if (capRear)
            cage.AddFace(Enumerable.Range(0, sides).Reverse().ToArray(), thicknessMm, material, HullSectorKind.Solid);
        if (capFront)
            cage.AddFace(Enumerable.Range((stations.Length - 1) * sides, sides).ToArray(), thicknessMm, material, HullSectorKind.Solid);

        cage.SetAllEdgeCreases(crease);
        return cage;
    }
}
