using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Prototypes.Maps;
using Silk.NET.Maths;

namespace Asswipe.Shared.Maps;

/// <summary>
/// Deterministic semi-procedural settlement planner (shared across client &amp; server):
/// <list type="number">
/// <item>Routes road edges along terrain contours via Galin et al. (2010) anisotropic weighted A* when <c>AutoRoute</c> is enabled.</item>
/// <item>Samples terrain-conforming road stations and intersection hubs onto spherical planets or flat ground.</item>
/// <item>Generates road-frontage building lots with overlap, water, and slope rejection plus corner detection.</item>
/// <item>Auto-picks modular buildings from <see cref="SettlementBuildingPrototype"/> with neighbor-diversity penalties and Lipp et al. (2011) anchored overrides.</item>
/// <item>Emits street lamps, market stalls, village wells, and foliage-clearing pads.</item>
/// </list>
/// </summary>
public static class SettlementPlanner
{
    public readonly record struct RoadPoint(Vector3D<double> Position, Vector3 Up, Vector3 Right, float DistanceMeters);

    public sealed class RoadRibbonPlan
    {
        public int EdgeIndex;
        public float Width;
        public float StartHubRadius;
        public float EndHubRadius;
        public List<RoadPoint> Stations = new();
    }

    public readonly record struct HubPlan(int NodeId, Vector3D<double> Position, Quaternion Rotation, float Radius);

    /// <param name="SideDoor">How far toward the street from its middle a door in its right wall is (m), or none.</param>
    public readonly record struct BuildingLot(
        string LotKey,
        string BuildingId,
        string TrimStyle,
        Vector3D<double> Position,
        Quaternion Rotation,
        Vector2 Footprint,
        float Height,
        bool Anchored,
        bool IsCorner,
        float? SideDoor);

    public readonly record struct PropPlacement(string Archetype, string TrimStyle, Vector3D<double> Position, Quaternion Rotation);

    public readonly record struct ClearingPad(Vector3D<double> Position, float Radius);

    public sealed class TownSquarePlan
    {
        public Vector3D<double> Center;
        public Vector3 Up;
        public float Radius;
        public readonly List<Vector3D<double>> RingInner = new();
        public readonly List<Vector3D<double>> RingOuter = new();
        // Local 2D tangent polygon used to keep the plaza clear of inward buildings
        public Vector3 TangentU, TangentV;
        public readonly List<Vector2> Poly2D = new();
    }

    public sealed class AlleywayPlan
    {
        public float Width;
        public bool IsMud;
        public readonly List<RoadPoint> Stations = new();
    }

    public sealed class Plan
    {
        public Vector3D<double> Anchor;
        public readonly List<RoadRibbonPlan> Roads = new();
        public readonly List<HubPlan> Hubs = new();
        public readonly List<TownSquarePlan> Squares = new();
        public readonly List<AlleywayPlan> Alleyways = new();
        public readonly List<BuildingLot> Buildings = new();
        public readonly List<PropPlacement> Props = new();
        public readonly List<ClearingPad> Clearings = new();
    }

    /// <summary>Context describing the surface the settlement sits on (either a spherical planet or a flat Y=0 plane).</summary>
    public readonly record struct SurfaceContext(PlanetGround? Ground, PlanetFrame Frame, double SeaLevelMeters, bool IsPlanet);

    public static Plan Build(in SettlementComponent comp, in SurfaceContext surface, IReadOnlyList<SettlementBuildingPrototype> kit)
    {
        var plan = new Plan();
        if (comp.Nodes == null || comp.Nodes.Count == 0 || comp.Edges == null || comp.Edges.Count == 0)
            return plan;

        var nodeById = new Dictionary<int, SettlementNode>(comp.Nodes.Count);
        foreach (var n in comp.Nodes)
            nodeById[n.Id] = n;

        // Compute world surface position & up vector for every input node
        var nodePos = new Dictionary<int, (Vector3D<double> Pos, Vector3 Up)>(comp.Nodes.Count);
        Vector3D<double> sumPos = default;
        int posCount = 0;
        foreach (var n in comp.Nodes)
        {
            var p = SampleNode(n, surface);
            nodePos[n.Id] = p;
            sumPos += p.Pos;
            posCount++;
        }
        plan.Anchor = posCount > 0 ? sumPos / posCount : Vector3D<double>.Zero;

        // Automatically detect crisscrossing road edges and split them into clean X / + junctions!
        var workEdges = new List<SettlementEdge>(comp.Edges.Count + 8);
        foreach (var e in comp.Edges)
            if (nodeById.ContainsKey(e.A) && nodeById.ContainsKey(e.B) && e.A != e.B)
                workEdges.Add(new SettlementEdge { A = e.A, B = e.B, Width = e.Width });

        SplitCrossingRoads(nodePos, workEdges, plan.Anchor, surface);

        var degree = new Dictionary<int, int>(nodePos.Count);
        foreach (int id in nodePos.Keys) degree[id] = 0;
        foreach (var e in workEdges)
        {
            if (!nodePos.ContainsKey(e.A) || !nodePos.ContainsKey(e.B) || e.A == e.B) continue;
            degree[e.A]++;
            degree[e.B]++;
        }

        float baseWidth = Math.Clamp(comp.RoadWidth, 3.0f, 18.0f);
        bool paved = comp.RoadClass != SettlementRoadClass.Dirt;
        float sidewalkW = paved ? 1.55f : 0.25f;

        // 1. Build road hubs at nodes with degree >= 1 and record per-node hub radius so road ribbons trim cleanly to the rim!
        //    - deg >= 3 (crossroads/T): compact junction disc matching incoming road+curb throats
        //    - deg == 2 (road bend / Town Square corner): matches road half-width cleanly so hubs never bulge outside square corners!
        //    - deg == 1 (dead-end cul-de-sac): tidy turnaround circle
        var hubRadiusByNode = new Dictionary<int, float>(nodePos.Count);
        foreach (var kv in nodePos)
        {
            int nid = kv.Key;
            int deg = degree.GetValueOrDefault(nid);
            if (deg < 1) continue;
            var (pos, up) = kv.Value;
            var rot = QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up);
            float r = deg >= 3 ? baseWidth * 0.66f + sidewalkW * 0.85f
                    : deg == 2 ? baseWidth * 0.50f
                    : baseWidth * 0.54f;
            hubRadiusByNode[nid] = r;
            plan.Hubs.Add(new HubPlan(nid, pos, rot, r));
            plan.Clearings.Add(new ClearingPad(pos, r + 4.5f));
        }

        // 2. Route & sample every road edge (using post-crossing-split edges!)
        var roadSamplesForClearance = new List<(Vector3D<double> Pos, float HalfClear, int EdgeIndex)>(512);
        for (int ei = 0; ei < workEdges.Count; ei++)
        {
            var edge = workEdges[ei];
            if (!nodePos.TryGetValue(edge.A, out var pA) || !nodePos.TryGetValue(edge.B, out var pB)) continue;
            float w = edge.Width > 0.5f ? Math.Clamp(edge.Width, 3.0f, 18.0f) : baseWidth;

            var rawPts = comp.AutoRoute && surface.IsPlanet && surface.Ground != null
                ? RouteAnisotropicOnPlanet(pA.Pos, pB.Pos, surface)
                : SampleStraightGeodesic(pA.Pos, pB.Pos, surface, 3.0);

            // Organic medieval road meandering: gently curves every road between nodes (zero at endpoints!)
            // so village & town streets feel walked-in and organic rather than robotically straight.
            rawPts = ApplyOrganicRoadMeander(rawPts, surface, comp.Seed, ei);

            if (rawPts.Count < 2) continue;

            var ribbon = new RoadRibbonPlan
            {
                EdgeIndex = ei,
                Width = w,
                StartHubRadius = hubRadiusByNode.GetValueOrDefault(edge.A, 0f),
                EndHubRadius = hubRadiusByNode.GetValueOrDefault(edge.B, 0f)
            };
            float cumDist = 0f;
            for (int i = 0; i < rawPts.Count; i++)
            {
                var cur = rawPts[i];
                if (i > 0) cumDist += (float)(cur.Pos - rawPts[i - 1].Pos).Length;
                Vector3 fwd;
                if (i == 0) fwd = (rawPts[1].Pos - cur.Pos).ToFloat();
                else if (i == rawPts.Count - 1) fwd = (cur.Pos - rawPts[i - 1].Pos).ToFloat();
                else fwd = (rawPts[i + 1].Pos - rawPts[i - 1].Pos).ToFloat();
                fwd -= cur.Up * Vector3.Dot(fwd, cur.Up);
                fwd = fwd.LengthSquared() > 1e-6f ? Vector3.Normalize(fwd) : Vector3.UnitZ;
                Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, cur.Up));
                ribbon.Stations.Add(new RoadPoint(cur.Pos, cur.Up, right, cumDist));

                // Track clearance at EVERY station so buildings never encroach on roads or cross-streets
                roadSamplesForClearance.Add((cur.Pos, w * 0.5f + sidewalkW + 0.55f, ei));
                if (i == 0 || i == rawPts.Count - 1 || (i & 1) == 0)
                    plan.Clearings.Add(new ClearingPad(cur.Pos, w * 0.5f + sidewalkW + 3.8f));
            }
            plan.Roads.Add(ribbon);
        }

        // 2b. Detect closed road loops (3..6 nodes) and automatically turn them into paved Town Squares (Marktplatz)!
        BuildClosedLoopTownSquares(comp, workEdges, surface, nodePos, plan);

        // 3. Build override lookup (Lipp et al. 2011 anchored assignments)
        var overrides = new Dictionary<string, SettlementLotOverride>(StringComparer.OrdinalIgnoreCase);
        if (comp.Overrides != null)
            foreach (var ov in comp.Overrides)
                if (!string.IsNullOrWhiteSpace(ov.LotKey)) overrides[ov.LotKey] = ov;

        // 4. Filter building kit by style & density
        var allKit = kit.Where(b => b != null && !string.IsNullOrWhiteSpace(b.ID)).ToList();
        if (allKit.Count == 0) return plan;
        var kitById = allKit.ToDictionary(b => b.ID, StringComparer.OrdinalIgnoreCase);

        float density = Math.Clamp(comp.Density, 0.1f, 1.0f);
        var style = comp.Style;
        var styleCandidates = allKit.Where(b => b.Weight > 0f && (b.Styles == null || b.Styles.Count == 0 || b.Styles.Contains(style))
            && density >= b.MinDensity - 0.1f && density <= b.MaxDensity + 0.1f).ToList();
        if (styleCandidates.Count == 0) styleCandidates = allKit;

        // 5. March along both sides of every road ribbon to generate building lots + street lamps
        var placedBounds = new List<(Vector3D<double> Pos, float Radius)>(128);
        float spacingGap = comp.Style switch
        {
            SettlementStyle.City => MathF.Max(1.0f, 3.2f - density * 2.0f),
            SettlementStyle.Town => MathF.Max(1.8f, 5.2f - density * 2.8f),
            _ => MathF.Max(3.2f, 9.0f - density * 4.5f)
        };
        float setback = comp.Style switch
        {
            SettlementStyle.City => 1.8f,
            SettlementStyle.Town => 2.35f,
            _ => 2.8f
        };

        string defaultTrim = comp.Style == SettlementStyle.Village ? "ArchVillage" : "ArchTown";
        var alleyCandidates = new List<(int RoadIdx, int Side, float Gap, float AlleyD)>(32);

        for (int ri = 0; ri < plan.Roads.Count; ri++)
        {
            var ribbon = plan.Roads[ri];
            if (ribbon.Stations.Count < 2) continue;
            float totalLen = ribbon.Stations[^1].DistanceMeters;
            if (totalLen < 8.0f) continue;

            // Street lamps along town/city sidewalks (and sparse rustic lamps in villages)
            float lampStep = comp.Style == SettlementStyle.Village ? 28f : comp.Style == SettlementStyle.Town ? 18f : 15f;
            float lampEdgeOff = ribbon.Width * 0.5f + (paved ? 0.55f : 0.9f);
            for (float d = lampStep * 0.5f; d < totalLen - 4.0f; d += lampStep)
            {
                int side = (((int)(d / lampStep) + ri) & 1) == 0 ? 1 : -1;
                var st = InterpolateStation(ribbon.Stations, d);
                var lp = ProjectSurface(st.Position + (st.Right * (side * lampEdgeOff)).ToDouble(), surface, out var lUp, out double lH, out _);
                if (surface.IsPlanet && lH < surface.SeaLevelMeters + 0.3) continue;
                var towardRoad = Vector3.Normalize(-st.Right * side);
                var rot = UprightFacing(lUp, towardRoad);
                plan.Props.Add(new PropPlacement("StreetLamp", defaultTrim, lp, rot));
            }

            // Building lots on Left (-1) and Right (+1) sides (keep clear of intersection hubs at both ends!)
            float endMargin = MathF.Max(10.5f, ribbon.Width * 1.35f);
            foreach (int side in new[] { -1, 1 })
            {
                float cursor = endMargin;
                int slotIdx = 0;
                float roomFrom = -1f;
                string lastBuildingId = string.Empty;
                var sidePlaced = new List<(float StartD, float EndD, float MidD)>(8);

                while (cursor < totalLen - endMargin)
                {
                    string lotKey = $"e{ribbon.EdgeIndex}_{(side > 0 ? 'R' : 'L')}{slotIdx}";
                    slotIdx++;

                    var st = InterpolateStation(ribbon.Stations, cursor);
                    bool isCorner = cursor < 15.0f || cursor > totalLen - 15.0f;

                    overrides.TryGetValue(lotKey, out var ov);
                    if (ov != null && ov.Action == SettlementLotAction.Clear)
                    {
                        cursor += 7.5f + spacingGap;
                        continue;
                    }

                    SettlementBuildingPrototype? picked = null;
                    bool anchored = false;
                    float yawOff = 0f;

                    if (ov != null && ov.Action is SettlementLotAction.Swap or SettlementLotAction.Pin
                        && kitById.TryGetValue(ov.BuildingId, out var forced))
                    {
                        picked = forced;
                        anchored = true;
                        yawOff = ov.YawOffset;
                    }
                    else
                    {
                        picked = PickBuilding(styleCandidates, comp.Seed, lotKey, isCorner, lastBuildingId);
                    }

                    if (picked == null) { cursor += 8.0f; continue; }
                    if (!anchored) roomFrom = -1f;

                    float lotW = MathF.Max(4f, picked.Footprint.X);
                    float lotD = MathF.Max(4f, picked.Footprint.Y);
                    float lotRadius = MathF.Sqrt(lotW * lotW + lotD * lotD) * 0.5f;
                    float offsetDist = ribbon.Width * 0.5f + sidewalkW + setback + lotD * 0.5f;

                    var candPos = ProjectSurface(st.Position + (st.Right * (side * offsetDist)).ToDouble(), surface, out var up, out double hSurf, out float slopeDeg);

                    // A building that was put here on purpose may be long or deep: its walls are what needs room, not the circle around them.
                    var (acrossLot, deepLot) = (Vector3.Normalize(Vector3.Cross(st.Right, st.Up)), Vector3.Normalize(st.Right));
                    if (MathF.Abs(yawOff) > 0.01f)
                    {
                        var yawRot = Quaternion.CreateFromAxisAngle(up, yawOff * (MathF.PI / 180f));
                        acrossLot = Vector3.Transform(acrossLot, yawRot);
                        deepLot = Vector3.Transform(deepLot, yawRot);
                    }
                    float FromWalls(Vector3D<double> point)
                    {
                        var off = (point - candPos).ToFloat();
                        float x = MathF.Max(0f, MathF.Abs(Vector3.Dot(off, acrossLot)) - lotW * 0.5f), z = MathF.Max(0f, MathF.Abs(Vector3.Dot(off, deepLot)) - lotD * 0.5f);
                        return MathF.Sqrt(x * x + z * z);
                    }

                    bool valid = true;
                    // Reject underwater or too-steep cliff lots (unless explicitly pinned at its exact clicked spot, never when slid up to 26 m away)
                    bool checkTerrain = !anchored || roomFrom >= 0f;
                    if (checkTerrain)
                    {
                        if (surface.IsPlanet && hSurf < surface.SeaLevelMeters + 0.5) valid = false;
                        if (slopeDeg > picked.MaxSlopeDeg) valid = false;
                    }
                    // Reject lots whose footprint falls inside or encroaches on a closed-loop Town Square (keep Marktplatz crisp & open!)
                    if (valid && checkTerrain && IsInsideOrNearAnyTownSquare(candPos, plan.Squares, lotRadius * 0.95f + 0.6f))
                        valid = false;
                    // Reject overlap with any intersection hub (never block a crossroads!)
                    if (valid)
                    {
                        for (int k = 0; k < plan.Hubs.Count; k++)
                        {
                            float req = plan.Hubs[k].Radius + lotRadius * 0.92f + 1.2f;
                            if (anchored ? FromWalls(plan.Hubs[k].Position) < plan.Hubs[k].Radius + 1.2f : (candPos - plan.Hubs[k].Position).LengthSquared < req * req) { valid = false; break; }
                        }
                    }
                    // Reject overlap with any road ribbon (full footprint clearance against crossing roads, depth clearance against own road)
                    if (valid)
                    {
                        for (int k = 0; k < roadSamplesForClearance.Count; k++)
                        {
                            var rs = roadSamplesForClearance[k];
                            float bClear = rs.EdgeIndex == ribbon.EdgeIndex ? lotD * 0.58f + 0.45f : lotRadius * 0.96f + 0.35f;
                            float req = rs.HalfClear + bClear;
                            if (anchored ? FromWalls(rs.Pos) < rs.HalfClear + 0.35f : (candPos - rs.Pos).LengthSquared < req * req) { valid = false; break; }
                        }
                    }
                    // Reject overlap with already-placed buildings (leave crisp roof-overhang clearance)
                    if (valid)
                    {
                        for (int k = 0; k < placedBounds.Count; k++)
                        {
                            float req = placedBounds[k].Radius + lotRadius * 0.98f + 0.35f;
                            if (anchored ? FromWalls(placedBounds[k].Pos) < placedBounds[k].Radius + 0.35f : (candPos - placedBounds[k].Pos).LengthSquared < req * req) { valid = false; break; }
                        }
                    }

                    // A building that was put here on purpose is moved along the road until it has room. Only then its lot stays empty.
                    if (!valid && anchored)
                    {
                        if (roomFrom < 0f) roomFrom = cursor;
                        if (cursor - roomFrom < MostMoved && cursor + 1f < totalLen - endMargin) { cursor += 1f; slotIdx--; continue; }
                        cursor = roomFrom;
                    }
                    roomFrom = -1f;

                    if (valid)
                    {
                        // Building +Z front door faces directly toward the road!
                        Vector3 towardRoad = Vector3.Normalize(-st.Right * side);
                        var rot = UprightFacing(up, towardRoad);
                        if (MathF.Abs(yawOff) > 0.01f)
                            rot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(up, yawOff * (MathF.PI / 180f)) * rot);

                        // A +X side entrance door: never place its opening onto a steep cliff drop!
                        if (!anchored && HouseDesigns.SideDoor(picked.House) != null)
                        {
                            var sideDir = Vector3.Transform(Vector3.UnitX, rot);
                            ProjectSurface(candPos + (sideDir * (lotW * 0.5f + 2.8f)).ToDouble(), surface, out _, out double sideH, out float sideSlope);
                            bool unsafeDrop = (surface.IsPlanet && sideH < surface.SeaLevelMeters + 0.5)
                                || sideSlope > 15.0f
                                || (hSurf - sideH) > 0.85;
                            if (unsafeDrop)
                            {
                                var alt = styleCandidates
                                    .Where(b => HouseDesigns.SideDoor(b.House) == null
                                        && b.Footprint.X <= lotW + 0.5f && b.Footprint.Y <= lotD + 0.5f)
                                    .OrderByDescending(b => b.Footprint.Y)
                                    .FirstOrDefault();
                                if (alt != null)
                                {
                                    picked = alt;
                                    lotW = MathF.Max(4f, picked.Footprint.X);
                                    lotD = MathF.Max(4f, picked.Footprint.Y);
                                    lotRadius = MathF.Sqrt(lotW * lotW + lotD * lotD) * 0.5f;
                                    // Re-project candPos at the new building's proper street setback so its front door stays flush with the sidewalk!
                                    offsetDist = ribbon.Width * 0.5f + sidewalkW + setback + lotD * 0.5f;
                                    candPos = ProjectSurface(st.Position + (st.Right * (side * offsetDist)).ToDouble(), surface, out up, out hSurf, out slopeDeg);
                                    rot = UprightFacing(up, towardRoad);
                                    if (MathF.Abs(yawOff) > 0.01f)
                                        rot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(up, yawOff * (MathF.PI / 180f)) * rot);
                                }
                            }
                        }

                        // Slight vertical tuck (-0.15 m) so plinth base embeds cleanly into ground
                        var groundedPos = candPos - (up * 0.15f).ToDouble();
                        plan.Buildings.Add(new BuildingLot(
                            lotKey, picked.ID, picked.TrimStyle,
                            groundedPos, rot, picked.Footprint, picked.Height, anchored, isCorner, HouseDesigns.SideDoor(picked.House)));
                        placedBounds.Add((candPos, lotRadius));
                        plan.Clearings.Add(new ClearingPad(candPos, lotRadius + 3.0f));
                        lastBuildingId = picked.ID;
                        sidePlaced.Add((cursor - lotW * 0.5f, cursor + lotW * 0.5f, cursor));

                        // Occasional market stall next to corner shops / village roads
                        if (isCorner && HashUnit(comp.Seed, lotKey + "_stall") > 0.58f)
                        {
                            var stallPos = ProjectSurface(st.Position + (st.Right * (side * (ribbon.Width * 0.5f + sidewalkW + 1.4f))).ToDouble(), surface, out var sUp, out double sH, out float sSlope);
                            if ((!surface.IsPlanet || sH > surface.SeaLevelMeters + 0.4) && sSlope < 22f)
                                plan.Props.Add(new PropPlacement("MarketStall", picked.TrimStyle, stallPos, UprightFacing(sUp, towardRoad)));
                        }

                        cursor += lotW + spacingGap;
                    }
                    else
                    {
                        cursor += 4.5f;
                    }
                }

                // Record candidate gaps between neighboring houses; validate walkable corridors AFTER all roads place buildings!
                for (int ai = 0; ai < sidePlaced.Count - 1; ai++)
                {
                    float gap = sidePlaced[ai + 1].StartD - sidePlaced[ai].EndD;
                    // Minimum 2.8 m wall-to-wall gap (leaves >= 1.9 m clear human-walkable corridor past eaves/corbels!)
                    if (gap < 2.8f || gap > 9.5f) continue;
                    float alleyD = (sidePlaced[ai].EndD + sidePlaced[ai + 1].StartD) * 0.5f;
                    alleyCandidates.Add((ri, side, gap, alleyD));
                }
            }
        }

        // Helper: exact oriented 2D building footprint collision check against EVERY placed building across ALL roads!
        bool HitsAnyBuilding(in Vector3D<double> worldPos, float clearanceRadius)
        {
            for (int bi = 0; bi < plan.Buildings.Count; bi++)
            {
                var lot = plan.Buildings[bi];
                var rel = (worldPos - lot.Position).ToFloat();
                float maxR = MathF.Max(lot.Footprint.X, lot.Footprint.Y) * 0.75f + clearanceRadius;
                if (rel.LengthSquared() > maxR * maxR) continue;
                var local = Vector3.Transform(rel, Quaternion.Conjugate(lot.Rotation));
                if (MathF.Abs(local.X) < lot.Footprint.X * 0.5f + clearanceRadius
                    && MathF.Abs(local.Z) < lot.Footprint.Y * 0.5f + clearanceRadius)
                    return true;
            }
            return false;
        }

        // Helper: checks if an alley point actually reaches another road, hub, or Town Square (a real through-connection!)
        bool ReachesOtherStreetOrSquare(in Vector3D<double> worldPos, int sourceEdgeIdx)
        {
            if (IsInsideOrNearAnyTownSquare(worldPos, plan.Squares, 1.8f)) return true;
            for (int k = 0; k < roadSamplesForClearance.Count; k++)
            {
                var rs = roadSamplesForClearance[k];
                if (rs.EdgeIndex == sourceEdgeIdx) continue;
                float r = rs.HalfClear + 1.2f;
                if ((worldPos - rs.Pos).LengthSquared < r * r) return true;
            }
            return false;
        }

        // Helper: checks if an alley passes next to a +X side entrance door (making it a real side-door path!)
        bool NearAnySideDoor(in Vector3D<double> worldPos)
        {
            for (int bi = 0; bi < plan.Buildings.Count; bi++)
            {
                var lot = plan.Buildings[bi];
                if (lot.SideDoor is not { } sideDoor) continue;
                var doorWorld = lot.Position + Vector3.Transform(new Vector3(lot.Footprint.X * 0.5f + 1.1f, 0f, sideDoor), lot.Rotation).ToDouble();
                if ((worldPos - doorWorld).LengthSquared < 3.4 * 3.4) return true;
            }
            return false;
        }

        // Emit worn medieval alleyways ONLY when they are gently sloped (<= 14 deg, zero cliff drops!) AND actually lead
        // somewhere meaningful: either connecting to another street/Town Square OR serving a building's side entrance!
        for (int ci = 0; ci < alleyCandidates.Count; ci++)
        {
            var (ri, side, gap, alleyD) = alleyCandidates[ci];
            var ribbon = plan.Roads[ri];
            var stA = InterpolateStation(ribbon.Stations, alleyD);
            var alleyDir = Vector3.Normalize(stA.Right * side);
            // Join cleanly onto the main road verge so alleys never float disconnected in a lawn
            float alleyStart = ribbon.Width * 0.5f + (paved ? 0.35f : -0.15f);
            float alleyLen = 14.0f;
            var alleyMidWorld = stA.Position + (alleyDir * (alleyStart + 5.0f)).ToDouble();
            if (IsInsideAnyTownSquare(alleyMidWorld, plan.Squares)) continue;

            float alleyWidth = Math.Clamp((gap - 1.15f) * 0.62f, 1.35f, 2.25f);
            float minWalkClear = alleyWidth * 0.5f + 0.45f; // full shoulder + roof-eave clearance!
            // Keep organic meandering strictly inside the available clear corridor so paths NEVER wiggle into walls!
            float maxWig = MathF.Max(0f, (gap - alleyWidth) * 0.22f - 0.35f);
            float mudChance = comp.Style == SettlementStyle.Village ? 0.85f : 0.48f;
            // Dirt-road villages always use organic trodden mud/dirt alleys (never isolated cobble rectangles in grass!)
            bool isMud = comp.RoadClass == SettlementRoadClass.Dirt || HashUnit(comp.Seed, $"alley_{ri}_{side}_{ci}") < mudChance;
            float wiggleSign = HashUnit(comp.Seed, $"awig_{ri}_{side}_{ci}") > 0.5f ? 1f : -1f;

            var alley = new AlleywayPlan { Width = alleyWidth, IsMud = isMud };
            const int aSteps = 14;
            float cum = 0f;
            float wigPhase = HashUnit(comp.Seed, $"awigp_{ri}_{side}_{ci}") * MathF.Tau;
            Vector3D<double> prevP = default;
            double startH = 0.0, prevH = 0.0;
            bool connectedStreet = false;
            int lastSideDoorIdx = -1;
            Vector3 sideAxis = Vector3.Normalize(Vector3.Cross(stA.Up, alleyDir));
            for (int s = 0; s <= aSteps; s++)
            {
                float t = (float)s / aSteps;
                float dist = alleyStart + alleyLen * t;
                float env = MathF.Sin(t * MathF.PI);
                float wig = Math.Clamp(env * (0.45f * wiggleSign + MathF.Sin(t * MathF.Tau + wigPhase) * 0.22f), -maxWig, maxWig);
                var p = ProjectSurface(stA.Position + (alleyDir * dist + sideAxis * wig).ToDouble(), surface, out var aUp, out double aH, out float aSlope);
                if (surface.IsPlanet && aH < surface.SeaLevelMeters + 0.3) break;
                // Never run an alley over a cliff or steep embankment (> 14 deg slope or > 0.24 grade or > 1.35 m total drop)!
                if (aSlope > 14.0f) break;
                if (s == 0) startH = prevH = aH;
                else
                {
                    double stepLen = Math.Max(0.25, (p - prevP).Length);
                    if (Math.Abs(aH - prevH) / stepLen > 0.24 || Math.Abs(aH - startH) > 1.35) break;
                }
                if (HitsAnyBuilding(p, minWalkClear)) break; // never clip into any house wall or back-lot building!
                if (s > 0) cum += (float)(p - prevP).Length;
                var aRight = Vector3.Normalize(Vector3.Cross(alleyDir, aUp));
                alley.Stations.Add(new RoadPoint(p, aUp, aRight, cum));
                if (NearAnySideDoor(p)) lastSideDoorIdx = alley.Stations.Count - 1;
                if (s >= 2 && ReachesOtherStreetOrSquare(p, ribbon.EdgeIndex))
                {
                    connectedStreet = true;
                    break;
                }
                prevP = p;
                prevH = aH;
            }
            // Reject pointless dead-end alleys that don't connect to another street/square AND don't serve a side entrance!
            if (!connectedStreet)
            {
                if (lastSideDoorIdx < 2) continue;
                int keepCount = Math.Min(alley.Stations.Count, lastSideDoorIdx + 2);
                if (keepCount < alley.Stations.Count)
                    alley.Stations.RemoveRange(keepCount, alley.Stations.Count - keepCount);
                cum = alley.Stations[^1].DistanceMeters;
            }
            if (alley.Stations.Count < 4 || cum < 3.5f) continue;

            for (int s = 0; s < alley.Stations.Count; s++)
            {
                var cur = alley.Stations[s];
                if ((s % 3) == 0) plan.Clearings.Add(new ClearingPad(cur.Position, alleyWidth + 1.6f));
                Vector3 fwd = s == 0
                    ? (alley.Stations[1].Position - cur.Position).ToFloat()
                    : (s == alley.Stations.Count - 1
                        ? (cur.Position - alley.Stations[s - 1].Position).ToFloat()
                        : (alley.Stations[s + 1].Position - alley.Stations[s - 1].Position).ToFloat());
                fwd -= cur.Up * Vector3.Dot(fwd, cur.Up);
                if (fwd.LengthSquared() > 1e-6f)
                {
                    var rVec = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(fwd), cur.Up));
                    alley.Stations[s] = cur with { Right = rVec };
                }
            }
            plan.Alleyways.Add(alley);
        }

        ClearHouseFronts(plan);

        // Village stone well near the first degree>=2 hub (offset slightly to roadside plaza)
        if (comp.Style == SettlementStyle.Village && plan.Hubs.Count > 0)
        {
            var hub = plan.Hubs[0];
            var up = Vector3.Transform(Vector3.UnitY, hub.Rotation);
            var sideDir = Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            var wellPos = ProjectSurface(hub.Position + (sideDir * (hub.Radius + 3.2f)).ToDouble(), surface, out var wUp, out double wH, out float wSlope);
            bool clear = (!surface.IsPlanet || wH > surface.SeaLevelMeters + 0.5) && wSlope < 22f;
            for (int k = 0; clear && k < placedBounds.Count; k++)
                if ((wellPos - placedBounds[k].Pos).Length < placedBounds[k].Radius + 2.2) clear = false;
            if (clear)
                plan.Props.Add(new PropPlacement("StoneWell", "ArchVillage", wellPos, UprightFacing(wUp, -sideDir)));
        }

        return plan;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Organic Medieval Road Meandering & Closed-Loop Town Square (Marktplatz) Detection
    // ---------------------------------------------------------------------------------------------------------

    private static List<(Vector3D<double> Pos, Vector3 Up)> ApplyOrganicRoadMeander(
        List<(Vector3D<double> Pos, Vector3 Up)> pts, in SurfaceContext surface, int seed, int edgeIdx)
    {
        if (pts.Count < 4) return pts;
        double chord = (pts[^1].Pos - pts[0].Pos).Length;
        if (chord < 14.0) return pts;

        // Deterministic organic lateral bend (up to +-2.6 m on ~45 m streets, tapering smoothly to 0 at node junctions!)
        float r1 = HashUnit(seed, $"meander1_{edgeIdx}") * 2f - 1f;
        float r2 = HashUnit(seed, $"meander2_{edgeIdx}") * 2f - 1f;
        double amp1 = Math.Clamp(chord * 0.055, 0.7, 2.6) * (r1 >= 0f ? Math.Max(0.45f, r1) : Math.Min(-0.45f, r1));
        double amp2 = Math.Clamp(chord * 0.022, 0.25, 1.1) * r2;

        var outPts = new List<(Vector3D<double> Pos, Vector3 Up)>(pts.Count) { pts[0] };
        for (int i = 1; i < pts.Count - 1; i++)
        {
            double t = (double)i / (pts.Count - 1);
            var seg = (pts[i + 1].Pos - pts[i - 1].Pos).ToFloat();
            var up = pts[i].Up;
            seg -= up * Vector3.Dot(seg, up);
            if (seg.LengthSquared() < 1e-5f) { outPts.Add(pts[i]); continue; }
            var right = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(seg), up));
            // Envelope vanishes with zero derivative at both endpoints so hubs fuse seamlessly
            double env = Math.Sin(t * Math.PI);
            double offset = env * amp1 + Math.Sin(t * Math.Tau) * env * amp2;
            var bent = ProjectSurface(pts[i].Pos + (right * (float)offset).ToDouble(), surface, out var bUp, out double bh, out _);
            if (surface.IsPlanet && bh < surface.SeaLevelMeters + 0.4)
                outPts.Add(pts[i]);
            else
                outPts.Add((bent, bUp));
        }
        outPts.Add(pts[^1]);
        return outPts;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Automatic X / + Crossing Road Detection & Splitting
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Detects any two non-adjacent road segments that crisscross in the settlement's local tangent plane and splits
    /// both edges at a shared junction node (sampled onto the planet surface), turning crossing roads into a clean
    /// degree-4 <c>+</c> or <c>X</c> intersection hub with proper corner lots and zero overlapping roads!
    /// </summary>
    private static void SplitCrossingRoads(
        Dictionary<int, (Vector3D<double> Pos, Vector3 Up)> nodePos,
        List<SettlementEdge> edges,
        in Vector3D<double> anchor,
        in SurfaceContext surface)
    {
        if (edges.Count < 2 || nodePos.Count < 4) return;
        Vector3 anchorUp = Vector3.UnitY;
        foreach (var kv in nodePos) { anchorUp = kv.Value.Up; break; }
        Vector3 refAx = MathF.Abs(anchorUp.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        Vector3 tU = Vector3.Normalize(Vector3.Cross(refAx, anchorUp));
        Vector3 tV = Vector3.Cross(anchorUp, tU);

        var anchorPt = anchor;
        Vector2 Proj(in Vector3D<double> p)
        {
            var rel = (p - anchorPt).ToFloat();
            return new Vector2(Vector3.Dot(rel, tU), Vector3.Dot(rel, tV));
        }

        int nextId = 1;
        foreach (int id in nodePos.Keys)
            if (id >= nextId) nextId = id + 1;

        const int maxSplits = 24;
        for (int split = 0; split < maxSplits; split++)
        {
            bool didSplit = false;
            for (int i = 0; i < edges.Count && !didSplit; i++)
            {
                var e1 = edges[i];
                if (!nodePos.TryGetValue(e1.A, out var nA) || !nodePos.TryGetValue(e1.B, out var nB)) continue;
                Vector2 a = Proj(nA.Pos), b = Proj(nB.Pos);
                Vector2 r = b - a;

                for (int j = i + 1; j < edges.Count; j++)
                {
                    var e2 = edges[j];
                    // Skip edges that already share an endpoint
                    if (e1.A == e2.A || e1.A == e2.B || e1.B == e2.A || e1.B == e2.B) continue;
                    if (!nodePos.TryGetValue(e2.A, out var nC) || !nodePos.TryGetValue(e2.B, out var nD)) continue;
                    Vector2 c = Proj(nC.Pos), d = Proj(nD.Pos);
                    Vector2 s = d - c;

                    float denom = r.X * s.Y - r.Y * s.X;
                    if (MathF.Abs(denom) < 1e-4f) continue; // parallel or collinear

                    Vector2 ca = c - a;
                    float t = (ca.X * s.Y - ca.Y * s.X) / denom;
                    float u = (ca.X * r.Y - ca.Y * r.X) / denom;
                    if (t <= 0.04f || t >= 0.96f || u <= 0.04f || u >= 0.96f) continue;

                    // Crossing found! Project exact crossing point onto surface (snap to nearby node within 2.5 m if one exists)
                    var crossRaw = nA.Pos + (nB.Pos - nA.Pos) * t;
                    var crossSurf = ProjectSurface(crossRaw, surface, out var crossUp, out _, out _);

                    int crossId = -1;
                    foreach (var kv in nodePos)
                    {
                        if ((kv.Value.Pos - crossSurf).Length < 2.5)
                        {
                            crossId = kv.Key;
                            break;
                        }
                    }
                    if (crossId < 0)
                    {
                        crossId = nextId++;
                        nodePos[crossId] = (crossSurf, crossUp);
                    }

                    // Split both crossing edges into 4 clean spokes meeting at crossId (forming a true X / + junction!)
                    edges.RemoveAt(j);
                    edges.RemoveAt(i);
                    void AddUnique(int uId, int vId, float w)
                    {
                        if (uId == vId) return;
                        for (int k = 0; k < edges.Count; k++)
                            if ((edges[k].A == uId && edges[k].B == vId) || (edges[k].A == vId && edges[k].B == uId))
                                return;
                        edges.Add(new SettlementEdge { A = uId, B = vId, Width = w });
                    }
                    AddUnique(e1.A, crossId, e1.Width);
                    AddUnique(crossId, e1.B, e1.Width);
                    AddUnique(e2.A, crossId, e2.Width);
                    AddUnique(crossId, e2.B, e2.Width);
                    didSplit = true;
                    break;
                }
            }
            if (!didSplit) break;
        }
    }

    private static void BuildClosedLoopTownSquares(
        in SettlementComponent comp,
        List<SettlementEdge> workEdges,
        in SurfaceContext surface,
        Dictionary<int, (Vector3D<double> Pos, Vector3 Up)> nodePos,
        Plan plan)
    {
        if (workEdges.Count < 3 || nodePos.Count < 3) return;

        // Build adjacency list & edge->ribbon lookup so the plaza hugs the exact meandering road loop!
        var adj = new Dictionary<int, List<(int Neighbor, int EdgeIdx)>>();
        var edgeByPair = new Dictionary<(int, int), (int EdgeIdx, bool Reversed)>();
        for (int ei = 0; ei < workEdges.Count; ei++)
        {
            var e = workEdges[ei];
            if (!nodePos.ContainsKey(e.A) || !nodePos.ContainsKey(e.B) || e.A == e.B) continue;
            if (!adj.TryGetValue(e.A, out var la)) adj[e.A] = la = new();
            if (!adj.TryGetValue(e.B, out var lb)) adj[e.B] = lb = new();
            la.Add((e.B, ei));
            lb.Add((e.A, ei));
            edgeByPair[(e.A, e.B)] = (ei, false);
            edgeByPair[(e.B, e.A)] = (ei, true);
        }

        // Find minimal simple cycles of 3..6 nodes (deduplicated by canonical sorted node set)
        var seenCycles = new HashSet<string>();
        var cycles = new List<List<int>>();
        var path = new List<int>(8);

        void DfsCycle(int start, int cur)
        {
            if (!adj.TryGetValue(cur, out var nbrs)) return;
            foreach (var (next, _) in nbrs)
            {
                if (next == start && path.Count >= 3)
                {
                    var key = string.Join(",", path.OrderBy(x => x));
                    if (seenCycles.Add(key)) cycles.Add(new List<int>(path));
                    continue;
                }
                if (next <= start || path.Count >= 6 || path.Contains(next)) continue;
                path.Add(next);
                DfsCycle(start, next);
                path.RemoveAt(path.Count - 1);
            }
        }

        foreach (int nid in adj.Keys.OrderBy(x => x))
        {
            path.Clear();
            path.Add(nid);
            DfsCycle(nid, nid);
        }

        var ribbonByEdge = plan.Roads.ToDictionary(r => r.EdgeIndex);

        foreach (var cyc in cycles)
        {
            // Collect dense perimeter points along the loop's routed roads
            var perim = new List<Vector3D<double>>(cyc.Count * 6);
            Vector3D<double> sum = default;
            for (int i = 0; i < cyc.Count; i++)
            {
                int a = cyc[i], b = cyc[(i + 1) % cyc.Count];
                if (edgeByPair.TryGetValue((a, b), out var er) && ribbonByEdge.TryGetValue(er.EdgeIdx, out var rib) && rib.Stations.Count >= 2)
                {
                    int step = Math.Max(1, rib.Stations.Count / 5);
                    if (!er.Reversed)
                    {
                        for (int s = 0; s < rib.Stations.Count - 1; s += step)
                        { perim.Add(rib.Stations[s].Position); sum += rib.Stations[s].Position; }
                    }
                    else
                    {
                        for (int s = rib.Stations.Count - 1; s > 0; s -= step)
                        { perim.Add(rib.Stations[s].Position); sum += rib.Stations[s].Position; }
                    }
                }
                else if (nodePos.TryGetValue(a, out var np))
                {
                    perim.Add(np.Pos);
                    sum += np.Pos;
                }
            }
            if (perim.Count < 3) continue;

            var centerRaw = sum / perim.Count;
            var centerPos = ProjectSurface(centerRaw, surface, out var up, out double cH, out _);
            if (surface.IsPlanet && cH < surface.SeaLevelMeters + 0.5) continue;

            double maxR = 0.0;
            foreach (var p in perim) maxR = Math.Max(maxR, (p - centerPos).Length);
            if (maxR < 7.0 || maxR > 58.0) continue; // too tiny or giant ring highway

            var sq = new TownSquarePlan { Center = centerPos, Up = up, Radius = (float)maxR };
            var refAx = MathF.Abs(up.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            sq.TangentU = Vector3.Normalize(Vector3.Cross(refAx, up));
            sq.TangentV = Vector3.Cross(up, sq.TangentU);

            foreach (var p in perim)
            {
                sq.RingOuter.Add(p);
                var mid = ProjectSurface(centerPos + (p - centerPos) * 0.5, surface, out _, out _, out _);
                sq.RingInner.Add(mid);
                var rel = (p - centerPos).ToFloat();
                sq.Poly2D.Add(new Vector2(Vector3.Dot(rel, sq.TangentU), Vector3.Dot(rel, sq.TangentV)));
            }
            plan.Squares.Add(sq);

            // Clear all foliage across the Town Square and place classic European Marktplatz props (well + market stalls + lamps)!
            plan.Clearings.Add(new ClearingPad(centerPos, (float)maxR + 4.0f));
            string trim = comp.Style == SettlementStyle.Village ? "ArchVillage" : "ArchTown";
            plan.Props.Add(new PropPlacement("StoneWell", trim, centerPos, UprightFacing(up, sq.TangentU)));

            float stallDist = Math.Clamp((float)maxR * 0.34f, 4.5f, 9.5f);
            for (int k = 0; k < 3; k++)
            {
                float ang = k * (MathF.Tau / 3f) + 0.45f;
                var dir = sq.TangentU * MathF.Cos(ang) + sq.TangentV * MathF.Sin(ang);
                var sp = ProjectSurface(centerPos + (dir * stallDist).ToDouble(), surface, out var sUp, out double sH, out _);
                if (!surface.IsPlanet || sH > surface.SeaLevelMeters + 0.4)
                    plan.Props.Add(new PropPlacement("MarketStall", trim, sp, UprightFacing(sUp, -dir)));
            }
            for (int k = 0; k < 4; k++)
            {
                float ang = k * (MathF.PI * 0.5f) + 0.35f;
                var dir = sq.TangentU * MathF.Cos(ang) + sq.TangentV * MathF.Sin(ang);
                var lp = ProjectSurface(centerPos + (dir * (float)(maxR * 0.58)).ToDouble(), surface, out var lUp, out double lH, out _);
                if (!surface.IsPlanet || lH > surface.SeaLevelMeters + 0.4)
                    plan.Props.Add(new PropPlacement("StreetLamp", trim, lp, UprightFacing(lUp, -dir)));
            }
        }
    }

    public static bool IsInsideAnyTownSquare(in Vector3D<double> worldPos, List<TownSquarePlan> squares)
    {
        for (int s = 0; s < squares.Count; s++)
        {
            var sq = squares[s];
            var rel = (worldPos - sq.Center).ToFloat();
            if (rel.LengthSquared() > sq.Radius * sq.Radius * 1.15f) continue;
            var pt = new Vector2(Vector3.Dot(rel, sq.TangentU), Vector3.Dot(rel, sq.TangentV));
            bool inside = false;
            var poly = sq.Poly2D;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if (((poly[i].Y > pt.Y) != (poly[j].Y > pt.Y)) &&
                    (pt.X < (poly[j].X - poly[i].X) * (pt.Y - poly[i].Y) / (poly[j].Y - poly[i].Y + 1e-6f) + poly[i].X))
                    inside = !inside;
            }
            if (inside) return true;
        }
        return false;
    }

    private static bool IsInsideOrNearAnyTownSquare(in Vector3D<double> worldPos, List<TownSquarePlan> squares, float margin)
    {
        if (IsInsideAnyTownSquare(worldPos, squares)) return true;
        float m2 = margin * margin;
        for (int s = 0; s < squares.Count; s++)
        {
            var sq = squares[s];
            var rel = (worldPos - sq.Center).ToFloat();
            float maxR = sq.Radius + margin + 1.0f;
            if (rel.LengthSquared() > maxR * maxR) continue;
            var pt = new Vector2(Vector3.Dot(rel, sq.TangentU), Vector3.Dot(rel, sq.TangentV));
            var poly = sq.Poly2D;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                Vector2 a = poly[j], b = poly[i], ab = b - a;
                float ab2 = ab.LengthSquared();
                float t = ab2 > 1e-5f ? Math.Clamp(Vector2.Dot(pt - a, ab) / ab2, 0f, 1f) : 0f;
                if (Vector2.DistanceSquared(pt, a + ab * t) < m2) return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Galin et al. (2010) Anisotropic Terrain-Aware Road Routing on Spherical Planets
    // ---------------------------------------------------------------------------------------------------------

    private static List<(Vector3D<double> Pos, Vector3 Up)> RouteAnisotropicOnPlanet(Vector3D<double> startPos, Vector3D<double> endPos, in SurfaceContext surface)
    {
        double chord = (endPos - startPos).Length;
        // A street of a town is straight; only a longer road looks for a way around the hills. The land is shaped to the street.
        if (chord < 70.0 || surface.Ground == null)
            return SampleStraightGeodesic(startPos, endPos, surface, 2.8);

        // Build a compact local tangent grid around A->B (2D grid mapped onto the planet sphere)
        var mid = (startPos + endPos) * 0.5;
        var midLocal = Vector3D.Normalize(surface.Frame.In(mid));
        var axisUp = surface.Frame.OutWay(midLocal);
        var ab = endPos - startPos;
        var fwdD = ab - axisUp * Vector3D.Dot(ab, axisUp);
        if (fwdD.Length < 1.0) return SampleStraightGeodesic(startPos, endPos, surface, 2.8);
        fwdD = Vector3D.Normalize(fwdD);
        var rightD = Vector3D.Normalize(Vector3D.Cross(fwdD, axisUp));

        double step = Math.Clamp(chord / 18.0, 4.0, 14.0);
        int nx = Math.Clamp((int)Math.Ceiling(chord / step) + 4, 8, 32);
        int ny = Math.Clamp(nx / 2, 7, 17);
        if ((ny & 1) == 0) ny++;
        int halfY = ny / 2;

        // Grid point helper -> projects onto planet ground
        var heights = new double[nx * ny];
        var worldPts = new Vector3D<double>[nx * ny];
        var ups = new Vector3[nx * ny];
        var startOrigin = startPos - fwdD * (step * 1.5);

        for (int iy = 0; iy < ny; iy++)
        for (int ix = 0; ix < nx; ix++)
        {
            var flat = startOrigin + fwdD * (ix * step) + rightD * ((iy - halfY) * step);
            var localDir = Vector3D.Normalize(surface.Frame.In(flat));
            double h = surface.Ground.Underfoot(localDir);
            int idx = iy * nx + ix;
            heights[idx] = h;
            worldPts[idx] = surface.Frame.Out(localDir * (surface.Ground.Radius + h));
            ups[idx] = Vector3.Normalize(surface.Frame.OutWay(localDir).ToFloat());
        }

        int startCell = halfY * nx + 1;
        int goalCell = halfY * nx + Math.Min(nx - 2, (int)Math.Round((chord / step) + 1.5));

        // Weighted A* with Galin (2010) anisotropic slope + water penalties
        var gScore = new double[nx * ny];
        var parent = new int[nx * ny];
        Array.Fill(gScore, double.PositiveInfinity);
        Array.Fill(parent, -1);
        var open = new PriorityQueue<int, double>();
        gScore[startCell] = 0.0;
        open.Enqueue(startCell, chord);

        ReadOnlySpan<(int Dx, int Dy)> dirs = stackalloc (int, int)[]
        {
            (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)
        };
        int goalX = goalCell % nx, goalY = goalCell / nx;

        while (open.Count > 0)
        {
            int cur = open.Dequeue();
            if (cur == goalCell) break;
            int cx = cur % nx, cy = cur / nx;
            double ch = heights[cur];
            double curG = gScore[cur];

            for (int d = 0; d < dirs.Length; d++)
            {
                int nx2 = cx + dirs[d].Dx, ny2 = cy + dirs[d].Dy;
                if ((uint)nx2 >= (uint)nx || (uint)ny2 >= (uint)ny) continue;
                int nb = ny2 * nx + nx2;
                double dist = (dirs[d].Dx != 0 && dirs[d].Dy != 0) ? step * 1.41421356 : step;
                double nh = heights[nb];
                double slope = Math.Abs(nh - ch) / dist;
                // Anisotropic quadratic slope penalty (encourages switchbacks & hugging contours!) + heavy water avoidance
                double penalty = 1.0 + slope * slope * 24.0 + (slope > 0.35 ? 25.0 : 0.0);
                if (nh < surface.SeaLevelMeters + 0.5) penalty += 180.0;
                double candG = curG + dist * penalty;
                if (candG < gScore[nb])
                {
                    gScore[nb] = candG;
                    parent[nb] = cur;
                    double hEst = Math.Sqrt((goalX - nx2) * (goalX - nx2) + (goalY - ny2) * (goalY - ny2)) * step;
                    open.Enqueue(nb, candG + hEst);
                }
            }
        }

        // Reconstruct coarse path (or fallback to straight geodesic if unreachable)
        var coarse = new List<Vector3D<double>>();
        if (parent[goalCell] >= 0)
        {
            int c = goalCell;
            while (c >= 0)
            {
                coarse.Add(worldPts[c]);
                c = parent[c];
            }
            coarse.Reverse();
            coarse[0] = startPos;
            coarse[^1] = endPos;
        }
        else
        {
            return SampleStraightGeodesic(startPos, endPos, surface, 2.8);
        }

        // Three Chaikin corner-cutting passes eliminate A* diagonal stair-stepping into silky-smooth hillside curves!
        for (int pass = 0; pass < 3 && coarse.Count >= 3; pass++)
        {
            var smooth = new List<Vector3D<double>>(coarse.Count * 2) { coarse[0] };
            for (int i = 0; i < coarse.Count - 1; i++)
            {
                var p0 = coarse[i];
                var p1 = coarse[i + 1];
                if (i > 0) smooth.Add(p0 * 0.75 + p1 * 0.25);
                if (i < coarse.Count - 2) smooth.Add(p0 * 0.25 + p1 * 0.75);
            }
            smooth.Add(coarse[^1]);
            coarse = smooth;
        }

        var result = new List<(Vector3D<double> Pos, Vector3 Up)>();
        for (int i = 0; i < coarse.Count - 1; i++)
        {
            var seg = SampleStraightGeodesic(coarse[i], coarse[i + 1], surface, 2.8);
            int startIdx = i == 0 ? 0 : 1;
            for (int j = startIdx; j < seg.Count; j++) result.Add(seg[j]);
        }
        return result;
    }

    private static List<(Vector3D<double> Pos, Vector3 Up)> SampleStraightGeodesic(Vector3D<double> a, Vector3D<double> b, in SurfaceContext surface, double spacing)
    {
        double dist = (b - a).Length;
        int steps = Math.Max(1, (int)Math.Ceiling(dist / spacing));
        var list = new List<(Vector3D<double> Pos, Vector3 Up)>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            var p = a + (b - a) * t;
            var proj = ProjectSurface(p, surface, out var up, out _, out _);
            list.Add((proj, up));
        }
        return list;
    }

    private static (Vector3D<double> Pos, Vector3 Up) SampleNode(SettlementNode n, in SurfaceContext surface)
    {
        if (surface.IsPlanet && surface.Ground != null)
        {
            var level = SolarSystem.Level(n.Latitude, n.Longitude);
            var localDir = Vector3D.Transform(Vector3D<double>.UnitY, level);
            double r = surface.Ground.Radius + surface.Ground.Underfoot(localDir);
            return (surface.Frame.Out(localDir * r), Vector3.Normalize(surface.Frame.OutWay(localDir).ToFloat()));
        }
        return (new Vector3D<double>(n.X, 0.0, n.Z), Vector3.UnitY);
    }

    private static Vector3D<double> ProjectSurface(Vector3D<double> world, in SurfaceContext surface, out Vector3 up, out double heightMeters, out float slopeDeg)
    {
        if (surface.IsPlanet && surface.Ground != null)
        {
            var localDir = Vector3D.Normalize(surface.Frame.In(world));
            heightMeters = surface.Ground.Underfoot(localDir);
            up = Vector3.Normalize(surface.Frame.OutWay(localDir).ToFloat());
            // Estimate local slope via 2 tangent probes 2.5 m apart
            var refAx = Math.Abs(localDir.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX;
            var tU = Vector3D.Normalize(Vector3D.Cross(refAx, localDir));
            var tV = Vector3D.Cross(localDir, tU);
            double eps = 2.5 / surface.Ground.Radius;
            double hu = surface.Ground.Underfoot(Vector3D.Normalize(localDir + tU * eps));
            double hv = surface.Ground.Underfoot(Vector3D.Normalize(localDir + tV * eps));
            double grad = Math.Sqrt(((hu - heightMeters) / 2.5) * ((hu - heightMeters) / 2.5) + ((hv - heightMeters) / 2.5) * ((hv - heightMeters) / 2.5));
            slopeDeg = (float)(Math.Atan(grad) * (180.0 / Math.PI));
            return surface.Frame.Out(localDir * (surface.Ground.Radius + heightMeters));
        }
        up = Vector3.UnitY;
        heightMeters = 0.0;
        slopeDeg = 0f;
        return new Vector3D<double>(world.X, 0.0, world.Z);
    }

    private static RoadPoint InterpolateStation(List<RoadPoint> stations, float distance)
    {
        for (int i = 0; i < stations.Count - 1; i++)
        {
            var a = stations[i];
            var b = stations[i + 1];
            if (distance <= b.DistanceMeters || i == stations.Count - 2)
            {
                float span = MathF.Max(1e-4f, b.DistanceMeters - a.DistanceMeters);
                float t = Math.Clamp((distance - a.DistanceMeters) / span, 0f, 1f);
                var pos = a.Position + (b.Position - a.Position) * t;
                var up = Vector3.Normalize(Vector3.Lerp(a.Up, b.Up, t));
                var right = Vector3.Normalize(Vector3.Lerp(a.Right, b.Right, t));
                return new RoadPoint(pos, up, right, distance);
            }
        }
        return stations[^1];
    }

    private static Quaternion UprightFacing(Vector3 up, Vector3 forward)
    {
        var f = forward - up * Vector3.Dot(forward, up);
        f = f.LengthSquared() > 1e-6f ? Vector3.Normalize(f) : Vector3.Normalize(Vector3.Cross(up, MathF.Abs(up.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var r = Vector3.Normalize(Vector3.Cross(up, f));
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            r.X, r.Y, r.Z, 0,
            up.X, up.Y, up.Z, 0,
            f.X, f.Y, f.Z, 0,
            0, 0, 0, 1)));
    }

    /// <summary>How far along the road a building that was put on a lot looks for room (m).</summary>
    private const float MostMoved = 26f;

    private static SettlementBuildingPrototype? PickBuilding(List<SettlementBuildingPrototype> candidates, int seed, string lotKey, bool isCorner, string neighborId)
    {
        if (candidates.Count == 0) return null;
        float total = 0f;
        Span<float> weights = candidates.Count <= 32 ? stackalloc float[candidates.Count] : new float[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            var b = candidates[i];
            float w = MathF.Max(0.05f, b.Weight);
            if (isCorner && b.CornerPreferred) w *= 2.8f;
            if (!isCorner && b.CornerPreferred) w *= 0.45f;
            // Neighbor-diversity penalty (mini-WFC) so two identical buildings rarely sit side-by-side!
            if (candidates.Count > 1 && string.Equals(b.ID, neighborId, StringComparison.OrdinalIgnoreCase)) w *= 0.18f;
            weights[i] = w;
            total += w;
        }
        float pick = HashUnit(seed, lotKey) * total;
        float acc = 0f;
        for (int i = 0; i < candidates.Count; i++)
        {
            acc += weights[i];
            if (pick <= acc) return candidates[i];
        }
        return candidates[^1];
    }

    /// <summary>Moves lamps and stalls that stand in front of a house to its corner, out of the way to its door.</summary>
    private static void ClearHouseFronts(Plan plan)
    {
        const float frontDepth = 4.6f;
        for (int i = 0; i < plan.Props.Count; i++)
        {
            var prop = plan.Props[i];
            float halfWidth = prop.Archetype == "MarketStall" ? 1.7f : 0.35f;
            foreach (var lot in plan.Buildings)
            {
                var local = Vector3.Transform((prop.Position - lot.Position).ToFloat(), Quaternion.Conjugate(lot.Rotation));
                float half = lot.Footprint.X * 0.5f + halfWidth, ahead = local.Z - lot.Footprint.Y * 0.5f;
                if (MathF.Abs(local.X) >= half || ahead < 0f || ahead > frontDepth) continue;
                float shift = (local.X < 0f ? -half : half) - local.X;
                plan.Props[i] = prop with { Position = prop.Position + Vector3.Transform(new Vector3(shift, 0f, 0f), lot.Rotation).ToDouble() };
                break;
            }
        }
    }

    /// <summary>The same number for the same key in every run, unlike <see cref="string.GetHashCode()"/>.</summary>
    public static int StableHash(string key) => (int)(HashUnit(0, key) * 16777216f);

    private static float HashUnit(int seed, string key)
    {
        unchecked
        {
            uint h = (uint)seed * 2654435761u ^ 2166136261u;
            for (int i = 0; i < key.Length; i++)
            {
                h ^= key[i];
                h *= 16777619u;
            }
            h ^= h >> 13;
            h *= 1274126177u;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) / 16777216f;
        }
    }
}
