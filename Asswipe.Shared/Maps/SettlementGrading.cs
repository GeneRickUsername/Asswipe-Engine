using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Shapes the planet's ground for a settlement, in two passes: first the streets and squares, then every house on the height of
/// the street in front of its door, so that a door is never above or below the way to it. Everything that stands in the
/// settlement is then put on the finished ground.
/// </summary>
public static class SettlementGrading
{
    /// <summary>Steepest rise of a town square along its slope. On steeper land the rest is cut and filled at its edges.</summary>
    private const double SquareMostSlope = 0.25;
    /// <summary>From the front wall of a house to the edge of the street (m), where the house takes its height.</summary>
    private const double StreetFromFront = 2.4;
    /// <summary>The ground around a house over its origin (m): the plinth is in the ground and the floor 16 cm over it.</summary>
    private const double GroundOverOrigin = 0.08;

    /// <summary>Width of the bank around the flat ground of a house (m).</summary>
    private const double HouseBlend = 3.0;

    /// <summary>Grades the ground under <paramref name="plan"/> as <paramref name="ownerId"/> and moves the plan onto it. False if there was nothing to grade.</summary>
    public static bool Grade(SettlementPlanner.Plan plan, bool pavedRoad, PlanetGround ground, in PlanetFrame frame, int ownerId)
    {
        var squares = new List<TerrainGradePad>(plan.Squares.Count);
        foreach (var sq in plan.Squares) squares.Add(SquarePad(sq, ground, frame));
        StreetProfile.Apply(plan, pavedRoad, squares, ground, frame);
        var pads = StreetPads(plan, pavedRoad, squares, ground, frame);
        if (pads.Count == 0 && plan.Buildings.Count == 0) return false;
        ground.SetGradePads(ownerId, pads);
        LevelHousesWithStreet(plan, ground, frame);
        AddHousePads(pads, plan, ground, frame);
        ground.SetGradePads(ownerId, pads);
        ConformToGround(plan, ground, frame);
        return true;
    }

    private static Vector3D<double> OnGround(PlanetGround ground, in PlanetFrame frame, in Vector3D<double> worldPos, double over)
    {
        var local = frame.In(worldPos);
        double len = local.Length;
        if (len < 1e-6) return worldPos;
        var dir = local / len;
        return frame.Out(dir * (ground.Radius + ground.HeightOf(dir) + over));
    }

    private static void LevelHousesWithStreet(SettlementPlanner.Plan plan, PlanetGround ground, in PlanetFrame frame)
    {
        for (int i = 0; i < plan.Buildings.Count; i++)
        {
            var lot = plan.Buildings[i];
            var front = Vector3.Transform(Vector3.UnitZ, lot.Rotation).ToDouble();
            var street = frame.In(OnGround(ground, frame, lot.Position + front * (lot.Footprint.Y * 0.5 + StreetFromFront), 0.0));
            var own = frame.In(lot.Position);
            if (own.Length < 1e-6) continue;
            plan.Buildings[i] = lot with { Position = frame.Out(own / own.Length * (street.Length - GroundOverOrigin)) };
        }
    }

    /// <summary>The pad of a square lies along the land, as the roads around it do, and not level at the height of its middle.</summary>
    private static TerrainGradePad SquarePad(SettlementPlanner.TownSquarePlan sq, PlanetGround ground, in PlanetFrame frame)
    {
        var invTurn = Quaternion.Inverse(frame.TurnFloat);
        var middle = frame.In(sq.Center);
        var up = Vector3D.Normalize(middle);
        var axX = Vector3.Transform(sq.TangentU, invTurn).ToDouble();
        var axZ = Vector3.Transform(sq.TangentV, invTurn).ToDouble();

        // Least squares plane through the roads around the square.
        double xx = 0, xz = 0, zz = 0, xh = 0, zh = 0, mx = 0, mz = 0, mh = 0;
        int count = sq.RingOuter.Count;
        if (count == 0)
        {
            double fallbackR = Math.Max(4.0, sq.Radius * 0.92);
            return new TerrainGradePad(
                middle - up * 0.10, up, axX, axZ, fallbackR, fallbackR,
                blendMeters: 7.0, ground.Radius, TerrainGradePad.PrioritySquare, cornerRadius: fallbackR * 0.40);
        }
        var ring = new (double X, double Z, double H)[count];
        for (int i = 0; i < count; i++)
        {
            var p = frame.In(sq.RingOuter[i]);
            var rel = p - middle;
            ring[i] = (Vector3D.Dot(rel, axX), Vector3D.Dot(rel, axZ), Vector3D.Dot(rel, up));
            mx += ring[i].X / count; mz += ring[i].Z / count; mh += ring[i].H / count;
        }
        foreach (var (x, z, h) in ring)
        {
            double dx = x - mx, dz = z - mz, dh = h - mh;
            xx += dx * dx; xz += dx * dz; zz += dz * dz; xh += dx * dh; zh += dz * dh;
        }
        double det = xx * zz - xz * xz;
        double riseX = det > 1e-6 ? (xh * zz - zh * xz) / det : 0.0, riseZ = det > 1e-6 ? (zh * xx - xh * xz) / det : 0.0;
        double rise = Math.Sqrt(riseX * riseX + riseZ * riseZ);
        if (rise > SquareMostSlope) { riseX *= SquareMostSlope / rise; riseZ *= SquareMostSlope / rise; }

        var normal = Vector3D.Normalize(up - axX * riseX - axZ * riseZ);
        double halfR = Math.Max(4.0, sq.Radius * 0.92);
        return new TerrainGradePad(
            middle + up * (mh - mx * riseX - mz * riseZ - 0.10), normal, axX, axZ, halfR, halfR,
            blendMeters: 7.0, ground.Radius, TerrainGradePad.PrioritySquare, cornerRadius: halfR * 0.40);
    }

    private static List<TerrainGradePad> StreetPads(
        SettlementPlanner.Plan plan,
        bool pavedRoad,
        List<TerrainGradePad> squares,
        PlanetGround ground,
        in PlanetFrame frame)
    {
        var pads = new List<TerrainGradePad>(plan.Buildings.Count + plan.Squares.Count + plan.Hubs.Count + plan.Roads.Count * 8);
        var invTurn = Quaternion.Inverse(frame.TurnFloat);

        // 1. Sloped hillside road benches (PriorityRoad): keep cross-section level while following road grade smoothly!
        foreach (var ribbon in plan.Roads)
        {
            if (ribbon.Stations.Count < 2) continue;
            double halfW = ribbon.Width * 0.5 + (pavedRoad ? 1.65 : 0.65);
            int i = 0;
            while (i < ribbon.Stations.Count - 1)
            {
                int j = i + 1;
                var startPt = ribbon.Stations[i].Position;
                var startUp = ribbon.Stations[i].Up;
                while (j + 1 < ribbon.Stations.Count)
                {
                    var cand = ribbon.Stations[j + 1].Position;
                    if ((cand - startPt).Length > 9.5) break;
                    var chord = (cand - startPt).ToFloat();
                    chord -= startUp * Vector3.Dot(chord, startUp);
                    float cLen = chord.Length();
                    if (cLen < 0.25f) { j++; continue; }
                    var cDir = chord / cLen;
                    // One pad is one plane, so a road that bends up or down needs more of them.
                    float rise = Vector3.Dot((cand - startPt).ToFloat(), startUp) / cLen;
                    bool straight = true;
                    for (int k = i + 1; k <= j; k++)
                    {
                        var rel = (ribbon.Stations[k].Position - startPt).ToFloat();
                        float high = Vector3.Dot(rel, startUp);
                        rel -= startUp * high;
                        float along = Vector3.Dot(rel, cDir);
                        if ((rel - cDir * along).Length() > 0.28f || MathF.Abs(high - rise * along) > 0.05f) { straight = false; break; }
                    }
                    if (!straight) break;
                    j++;
                }

                // Tuck roadbed cleanly (-0.14 m paved / -0.09 m dirt) so road ribbons & flush dirt tracks ride cleanly
                // above LOD0/LOD1 terrain triangles while sitting naturally level with the surrounding grass lawn!
                double tuck = pavedRoad ? 0.14 : 0.09;
                var pA = frame.In(ribbon.Stations[i].Position) - Vector3.Transform(ribbon.Stations[i].Up, invTurn).ToDouble() * tuck;
                var pB = frame.In(ribbon.Stations[j].Position) - Vector3.Transform(ribbon.Stations[j].Up, invTurn).ToDouble() * tuck;
                pads.Add(TerrainGradePad.CreateRoadBench(pA, pB, halfW, blendMeters: 4.5, ground.Radius, TerrainGradePad.PriorityRoad));
                i = j;
            }
        }

        // 2. Intersection hubs & Town Squares (PrioritySquare)
        pads.AddRange(squares);
        foreach (var hub in plan.Hubs)
        {
            var localPos = frame.In(hub.Position);
            // A crossroads on the square already lies on the square's own plane; its natural height would leave a step in the paving.
            var hubDir = Vector3D.Normalize(localPos);
            if (squares.Any(sq => sq.TryEvaluate(hubDir, ground.Radius, out _, out double inSquare) && inSquare > 0.5)) continue;
            var localUp = localPos.Length > 1e-6 ? Vector3D.Normalize(localPos) : Vector3D<double>.UnitY;
            var localRot = Quaternion.Normalize(invTurn * hub.Rotation);
            var axX = Vector3.Transform(Vector3.UnitX, localRot).ToDouble();
            var axZ = Vector3.Transform(Vector3.UnitZ, localRot).ToDouble();
            double r = hub.Radius + 0.45;
            pads.Add(TerrainGradePad.CreateLevel(
                localPos - localUp * 0.09, axX, axZ, r, r,
                blendMeters: 3.5, ground.Radius, TerrainGradePad.PrioritySquare, cornerRadius: r * 0.85));
        }

        return pads;
    }

    private static void AddHousePads(List<TerrainGradePad> pads, SettlementPlanner.Plan plan, PlanetGround ground, in PlanetFrame frame)
    {
        var invTurn = Quaternion.Inverse(frame.TurnFloat);
        // Flat cut-and-fill pads under every enterable building (PriorityBuilding):
        //    lot.Position sits at y = 0 (plinth base) while interior FloorY = 0.24 m; grading to +0.08 m embeds the
        //    foundation plinth snugly into flat ground on all 4 sides while keeping terrain 16 cm below every interior floor!
        foreach (var lot in plan.Buildings)
        {
            var localPos = frame.In(lot.Position);
            var localUp = localPos.Length > 1e-6 ? Vector3D.Normalize(localPos) : Vector3D<double>.UnitY;
            var localRot = Quaternion.Normalize(invTurn * lot.Rotation);
            var axX = Vector3.Transform(Vector3.UnitX, localRot).ToDouble();
            var axZ = Vector3.Transform(Vector3.UnitZ, localRot).ToDouble();
            bool hasSideDoor = string.Equals(lot.Archetype, "ShopCorner", StringComparison.OrdinalIgnoreCase);
            // Extend flat yard landing generously outside ShopCorner's +X side door so stepping out NEVER drops off an embankment,
            // while keeping the +Z front margin tight so PriorityBuilding never creates a lip over adjacent sloped streets!
            double extraRight = hasSideDoor ? 1.85 : 0.0;
            double halfX = Math.Max(1.8, lot.Footprint.X * 0.5 + 0.42 + extraRight * 0.5);
            double halfZ = Math.Max(1.8, lot.Footprint.Y * 0.5 + 0.42);
            var padCenter = localPos + localUp * GroundOverOrigin + axX * (extraRight * 0.5);
            pads.Add(TerrainGradePad.CreateLevel(
                padCenter, axX, axZ, halfX, halfZ,
                blendMeters: hasSideDoor ? HouseBlend + 0.6 : HouseBlend, ground.Radius, TerrainGradePad.PriorityBuilding, cornerRadius: 0.65));
        }
    }

    /// <summary>
    /// Re-projects ground-hugging town square rings and alleyway ribbons onto the newly graded <see cref="PlanetGround"/>
    /// so plazas and alleys sit flush on freshly cut house pads and sloped embankments with zero gaps or clipping.
    /// </summary>
    private static void ConformToGround(SettlementPlanner.Plan plan, PlanetGround ground, PlanetFrame frame)
    {
        Vector3D<double> Snap(in Vector3D<double> worldPos, double extraMeters = 0.0)
        {
            var local = frame.In(worldPos);
            double len = local.Length;
            if (len < 1e-6) return worldPos;
            var dir = local / len;
            float surfH = MathF.Max(ground.HeightOf(dir), ground.Underfoot(dir));
            return frame.Out(dir * (ground.Radius + surfH + extraMeters));
        }

        foreach (var ribbon in plan.Roads)
        {
            for (int i = 0; i < ribbon.Stations.Count; i++)
            {
                var st = ribbon.Stations[i];
                ribbon.Stations[i] = st with { Position = Snap(st.Position, 0.04) };
            }
        }

        for (int i = 0; i < plan.Hubs.Count; i++)
        {
            var h = plan.Hubs[i];
            plan.Hubs[i] = h with { Position = Snap(h.Position, 0.04) };
        }

        foreach (var sq in plan.Squares)
        {
            sq.Center = Snap(sq.Center, 0.10);
            for (int i = 0; i < sq.RingInner.Count; i++) sq.RingInner[i] = Snap(sq.RingInner[i], 0.10);
            for (int i = 0; i < sq.RingOuter.Count; i++) sq.RingOuter[i] = Snap(sq.RingOuter[i], 0.10);
        }

        foreach (var alley in plan.Alleyways)
        {
            for (int i = 0; i < alley.Stations.Count; i++)
            {
                var st = alley.Stations[i];
                alley.Stations[i] = st with { Position = Snap(st.Position, 0.06) };
            }
        }

        for (int i = 0; i < plan.Props.Count; i++)
            plan.Props[i] = plan.Props[i] with { Position = Snap(plan.Props[i].Position) };
    }
}
